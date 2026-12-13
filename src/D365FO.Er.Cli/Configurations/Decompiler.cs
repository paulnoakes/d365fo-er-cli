using System.Xml;
using System.Xml.Linq;

namespace D365FO.Er.Cli.Configurations;

/// <summary>Options for <see cref="Decompiler"/>.</summary>
/// <param name="Language">The language of label texts; en-us when the label has no text in it.</param>
/// <param name="Component">Only components of this kind (DataModel, ModelMapping, Format, FormatMapping) or with this name.</param>
/// <param name="Path">Only this format element or data source: its path, names joined with '/'.</param>
/// <param name="Depth">Levels of elements and data sources to show; deeper levels are counted, not shown.</param>
/// <param name="MaxNodes">At most this many elements and data sources in all; the rest are counted.</param>
/// <param name="ParentFile">Finds the file of a parent configuration (ID, version) in the index; null when there is no index.</param>
public sealed record DecompileOptions(
    string Language = "en-us", string? Component = null, string? Path = null, int? Depth = null, int MaxNodes = 2000,
    Func<string, int?, string?>? ParentFile = null);

/// <summary>
/// Turns one exported ER configuration into a readable tree: data model records and
/// fields; data sources as a tree; format elements as a tree, each with its bindings;
/// model mapping bindings; and a summary of the delta of a derived component.
/// Label references (@GER_LABEL:Id) are replaced with their text. Formula trees and
/// embedded templates are left out; the formula text is kept.
/// </summary>
public static class Decompiler
{
    internal static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreWhitespace = true,
        IgnoreProcessingInstructions = true,
    };

    private static readonly Dictionary<string, string> Multiplicity = new()
    {
        ["0"] = "Unknown", ["1"] = "Exactly one", ["10"] = "Zero or one", ["20"] = "One or many", ["200"] = "Zero or many",
    };

    private static readonly Dictionary<string, string> DelimiterType = new()
    {
        ["0"] = "None", ["1"] = "CR LF", ["2"] = "CR", ["3"] = "LF", ["4"] = "Tab", ["5"] = "Space",
    };

    private static readonly Dictionary<string, string> ReplicationDirection = new()
    {
        ["0"] = "None", ["1"] = "Vertical", ["2"] = "Horizontal",
    };

    // Attributes that are not shown as properties: identity, or shown elsewhere.
    private static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "ID.", "Name", "Label", "Description", "ExpressionAsString", "SyntaxVersion",
    };

    public static object Decompile(string path, DecompileOptions options)
    {
        var info = ConfigurationReader.Read(path);
        var root = LoadLight(path);

        var labels = Labels(root, options.Language);
        var labelSources = ParentLabels(info, labels, options);
        var context = new Context(labels, options);
        var versions = Child(root, "Contents.")?.Elements().ToList() ?? [];
        var count = Math.Min(versions.Count, info.Components.Count);

        // 1. Read the formats, then put the format mappings' bindings on their elements
        //    (the format is in the same file in most configurations).
        var formats = new Dictionary<string, FormatTree>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < count; i++)
        {
            if (info.Components[i].Kind == "Format" && Inner(versions[i]) is { } format)
            {
                formats[info.Components[i].Id ?? ""] = FormatTree.Read(format, context);
            }
        }

        var unplaced = new Dictionary<int, (bool OnFormat, List<object> Bindings)>();
        for (var i = 0; i < count; i++)
        {
            if (info.Components[i].Kind == "FormatMapping" && Inner(versions[i]) is { } mapping)
            {
                unplaced[i] = BindFormat(mapping, formats);
            }
        }

        // 2. Output the components that were asked for.
        var components = new List<object>();
        for (var i = 0; i < count; i++)
        {
            var summary = info.Components[i];
            if (options.Component is { } wanted
                && !summary.Kind.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(summary.Name, wanted, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var inner = Inner(versions[i]);
            object? body = summary.Kind switch
            {
                "DataModel" when inner is not null => DataModel(inner, context),
                "ModelMapping" when inner is not null => ModelMapping(inner, context),
                "FormatMapping" when inner is not null => new
                {
                    format = summary.Format,
                    dataSources = DataSources(inner, context),
                    // True: the bindings are on the elements of the format component.
                    bindingsOnFormat = unplaced[i].OnFormat,
                    bindings = unplaced[i].Bindings.Count > 0 ? unplaced[i].Bindings : null,
                },
                "Format" when formats.TryGetValue(summary.Id ?? "", out var tree) => tree.ToOutput(context),
                _ => null,
            };

            components.Add(new
            {
                kind = summary.Kind,
                id = summary.Id,
                version = summary.Version,
                name = summary.Name,
                derivedFrom = summary.DerivedFrom,
                content = body,
                delta = Delta(versions[i], formats.Values),
            });
        }

        if (options.Component is not null && components.Count == 0)
        {
            throw new ConfigurationReadException("COMPONENT_NOT_FOUND",
                $"No component is a '{options.Component}' or has that name. Components: " +
                string.Join(", ", info.Components.Select(c => $"{c.Kind} '{c.Name}'")) + ".");
        }

        if (options.Path is not null && !context.PathFound)
        {
            throw new ConfigurationReadException("PATH_NOT_FOUND",
                $"No format element or data source has the path '{options.Path}'. A path is the names from the root, joined with '/'.");
        }

        return new
        {
            file = info.File,
            configuration = info.Configuration,
            language = context.Language,
            components,
            // For formulas that use a label: @"GER_LABEL:Id" → labels[Id].
            labels = labels.Count > 0 ? new SortedDictionary<string, string>(labels, StringComparer.OrdinalIgnoreCase) : null,
            // A derived configuration uses labels of its parents (for example, of fields it inherits).
            labelsFrom = labelSources,
            limits = context.Omitted > 0
                ? new
                {
                    omittedNodes = context.Omitted,
                    hint = "Some elements or data sources are not shown. Use --path to show one part, or --depth and --max-nodes.",
                }
                : null,
        };
    }

    // ------------------------------------------------------------------ data model

    private static object DataModel(XElement model, Context context)
    {
        var records = Child(model, "Contents.")?.Elements()
            .Where(e => Is(e, "ERDataContainerDescriptor"))
            .Select(d =>
            {
                var items = Child(d, "Contents.")?.Elements().Where(e => Is(e, "ERDataContainerDescriptorItem")).ToList() ?? [];
                var isEnum = Attr(d, "IsEnum") == "1";
                return new
                {
                    name = Attr(d, "Name"),
                    root = Attr(d, "IsRoot") == "1" ? true : (bool?)null,
                    @enum = isEnum ? true : (bool?)null,
                    label = context.Label(Attr(d, "Label")),
                    description = context.Label(Attr(d, "Description")),
                    fields = isEnum ? null : items.Select(f => new
                    {
                        name = Attr(f, "Name"),
                        type = ContentReader.TypeName(Attr(f, "Type")),
                        typeDescriptor = Attr(f, "TypeDescriptor"),
                        label = context.Label(Attr(f, "Label")),
                        description = context.Label(Attr(f, "Description")),
                    }).ToList(),
                    values = isEnum ? items.Select(v => new { name = Attr(v, "Name"), label = context.Label(Attr(v, "Label")) }).ToList() : null,
                };
            })
            .ToList();

        return new { records };
    }

    // ------------------------------------------------------------------ mappings

    private static object ModelMapping(XElement mapping, Context context)
    {
        var bindings = Descendants(mapping, "ERDataContainerPathBinding")
            .Select(b => new { path = Attr(b, "Path"), formula = Attr(b, "ExpressionAsString") })
            .ToList();
        var validations = Descendants(mapping, "ERDataContainerPathValidationBinding")
            .Select(b => new { path = Attr(b, "Path"), rules = Rules(b), formula = Rules(b) is null ? Attr(b, "ExpressionAsString") : null })
            .ToList();
        var destinations = Descendants(mapping, "ERTableDestination")
            .Select(d => new { name = Attr(d, "Name"), table = Attr(d, "Table"), recordAction = Attr(d, "RecordAction") })
            .ToList();

        return new
        {
            model = new { id = Ref(Attr(mapping, "Model")), version = Attr(mapping, "ModelVersion"), name = Attr(mapping, "ModelName") },
            root = Attr(mapping, "DataContainerDescriptor"),
            direction = Attr(mapping, "Direction") == "1" ? "To destination" : "To model",
            dataSources = DataSources(mapping, context),
            bindings,
            validations = validations.Count > 0 ? validations : null,
            destinations = destinations.Count > 0 ? destinations : null,
        };
    }

    /// <summary>Puts the bindings of a format mapping on the elements of its format.</summary>
    /// <returns>Whether the format is in this file, and the bindings whose element is not.</returns>
    private static (bool OnFormat, List<object> Bindings) BindFormat(XElement mapping, Dictionary<string, FormatTree> formats)
    {
        formats.TryGetValue(Ref(Attr(mapping, "Format")) ?? "", out var format);
        var unplaced = new List<object>();
        foreach (var b in Descendants(mapping, "ERFormatComponentPropertyBinding"))
        {
            var target = Ref(Attr(b, "Component")) ?? "";
            var property = Attr(b, "PropertyName");
            object formula = Rules(b) is { } rules ? rules : Attr(b, "ExpressionAsString") ?? "";
            if (format is null || !format.Bind(target, property, formula))
            {
                unplaced.Add(new { element = target, property, formula });
            }
        }

        return (format is not null, unplaced);
    }

    /// <summary>Data sources are stored as a flat list with ParentPath; this makes the tree.</summary>
    private static List<object> DataSources(XElement mapping, Context context)
    {
        var definition = Child(mapping, "Datasource")?.Elements().FirstOrDefault();
        var items = Child(definition, "Contents.")?.Elements().Where(e => Is(e, "ERModelItemDefinition")).ToList() ?? [];

        // The list can name a child before its parent: make all nodes, then the tree.
        var nodes = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        var parents = new List<(Node Node, string? Parent)>();
        foreach (var item in items)
        {
            var value = Child(item, "ValueDefinition")?.Elements().FirstOrDefault();
            var handler = Child(value, "ValueSource")?.Elements().FirstOrDefault();
            var name = Attr(value, "Name") ?? "";
            var parent = Attr(item, "ParentPath");
            var path = string.IsNullOrEmpty(parent) ? name : $"{parent}/{name}";

            var node = new Node(name, path)
            {
                Kind = handler is null ? null : ContentReader.HandlerKind(handler.Name.LocalName),
                Label = context.Label(Attr(value, "Label")),
                Formula = Attr(handler, "ExpressionAsString"),
                Properties = Properties(handler, context),
            };

            nodes.TryAdd(path, node);
            parents.Add((node, string.IsNullOrEmpty(parent) ? null : parent));
        }

        var roots = new List<Node>();
        foreach (var (node, parent) in parents)
        {
            if (parent is not null && nodes.TryGetValue(parent, out var p) && p != node)
            {
                p.Children.Add(node);
            }
            else
            {
                // A parent path can name a field of another data source, for example
                // a calculated field under '$Payments/Creditor/PostalAddress'.
                node.Under = parent;
                roots.Add(node);
            }
        }

        return context.Output(context.Select(roots, nodes.Values));
    }

    // ------------------------------------------------------------------ format

    /// <summary>The element tree of one format, which the format mapping's bindings are put on.</summary>
    private sealed class FormatTree
    {
        private readonly Dictionary<string, Node> _byId = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<Node> _roots = [];
        private XElement _format = null!;

        public IReadOnlyDictionary<string, Node> ById => _byId;

        public static FormatTree Read(XElement format, Context context)
        {
            var tree = new FormatTree { _format = format };
            foreach (var e in Child(format, "Root")?.Elements() ?? [])
            {
                if (tree.Element(e, "", context) is { } node)
                {
                    tree._roots.Add(node);
                }
            }

            return tree;
        }

        private Node? Element(XElement e, string parentPath, Context context)
        {
            if (!ContentReader.IsFormatElement(e.Name.LocalName) || Attr(e, "ID.") is null)
            {
                return null;
            }

            var name = Attr(e, "Name") ?? Attr(e, "ExcelRange") ?? Attr(e, "ExcelSheetName");
            var path = name is null ? parentPath : parentPath.Length == 0 ? name : $"{parentPath}/{name}";
            var properties = Properties(e, context) ?? [];

            // The Excel or Word template: the one with the file, not the one under Attachment.
            if (Child(e, "ERTextFormatExcelTemplate") is { } template && Attr(template, "Filename") is { } file)
            {
                properties["template"] = file;
            }

            var node = new Node(name, path)
            {
                Kind = ContentReader.FormatElementKind(e.Name.LocalName),
                Label = context.Label(Attr(e, "Label")),
                Properties = properties.Count > 0 ? properties : null,
            };
            _byId[Ref(Attr(e, "ID."))!] = node;

            foreach (var child in Child(e, "Contents.")?.Elements() ?? [])
            {
                if (Element(child, path, context) is { } c)
                {
                    node.Children.Add(c);
                }
            }

            return node;
        }

        /// <returns>False if the element is not in this format.</returns>
        public bool Bind(string elementId, string? property, object formula)
        {
            if (!_byId.TryGetValue(elementId, out var node))
            {
                return false;
            }

            if (property is null && formula is string value)
            {
                node.Binding = value;
            }
            else
            {
                node.Bindings ??= [];
                node.Bindings[property ?? "Value"] = formula;
            }

            return true;
        }

        public object ToOutput(Context context)
        {
            var transformations = Descendants(_format, "ERNamedTextTransformation")
                .Select(t => new { name = Attr(t, "Name"), formula = Attr(t, "ExpressionAsString") })
                .ToList();
            var enums = Child(Child(Child(_format, "EnumList"), "EREnumDefinitionList"), "Contents.")?.Elements()
                .Select(e => new
                {
                    name = Attr(e, "Name"),
                    values = e.Descendants().Select(v => Attr(v, "Name")).Where(v => v is not null).ToList(),
                })
                .ToList();

            return new
            {
                type = Attr(_format, "Type"),
                import = Attr(_format, "DataImportSupport") == "1" ? true : (bool?)null,
                elementCount = _byId.Count,
                elements = context.Output(context.Select(_roots, _byId.Values)),
                transformations = transformations.Count > 0 ? transformations : null,
                enums = enums is { Count: > 0 } ? enums : null,
            };
        }
    }

    // ------------------------------------------------------------------ delta

    private static object? Delta(XElement version, IEnumerable<FormatTree> formats)
    {
        var delta = Child(version, "Delta");
        if (delta is null)
        {
            return null;
        }

        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, node) in formats.SelectMany(f => f.ById))
        {
            paths.TryAdd(id, node.Path);
        }

        string? Resolve(string? id) =>
            id is null ? null : paths.TryGetValue(Ref(id)!, out var p) && p.Length > 0 ? p : id;

        var operations = delta.Descendants()
            .Where(e => e.Name.LocalName.StartsWith("ERObjectOperation", StringComparison.OrdinalIgnoreCase)
                && !e.Name.LocalName.EndsWith("Sequence", StringComparison.OrdinalIgnoreCase))
            .Select(e => new
            {
                operation = e.Name.LocalName["ERObjectOperation".Length..],
                @object = Resolve(Attr(e, "Object")),
                properties = Attr(e, "ModifiedProperties"),
                destination = Resolve(Attr(e, "Destination") ?? Attr(e, "ObjectContainer")),
                data = Child(e, "Data")?.Elements().FirstOrDefault() is { } data
                    ? $"{data.Name.LocalName} {Attr(data, "Name")}".Trim()
                    : null,
            })
            .ToList();

        return new { count = operations.Count, operations = operations.Take(200) };
    }

    // ------------------------------------------------------------------ nodes and output

    private sealed class Node(string? name, string path)
    {
        public string? Name { get; } = name;
        public string Path { get; } = path;
        public string? Kind { get; init; }
        public string? Label { get; init; }
        public string? Formula { get; init; }
        public Dictionary<string, string>? Properties { get; init; }
        public string? Binding { get; set; }
        public string? Under { get; set; }
        public Dictionary<string, object>? Bindings { get; set; }
        public List<Node> Children { get; } = [];

        public int Count() => 1 + Children.Sum(c => c.Count());
    }

    private sealed class Context(Dictionary<string, string> labels, DecompileOptions options)
    {
        private int _shown;

        public DecompileOptions Options { get; } = options;
        public string Language { get; } = options.Language;
        public int Omitted { get; private set; }
        public bool PathFound { get; private set; }

        public string? Label(string? value)
        {
            if (value is null || !value.StartsWith("@GER_LABEL:", StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }

            return labels.TryGetValue(value["@GER_LABEL:".Length..], out var text) ? text : value;
        }

        /// <summary>With --path: the node with that path (or none). Without: all roots.</summary>
        public List<Node> Select(List<Node> roots, IEnumerable<Node> all)
        {
            if (Options.Path is not { } path)
            {
                return roots;
            }

            var match = all.FirstOrDefault(n => n.Name is not null
                && string.Equals(n.Path, path.Trim('/'), StringComparison.OrdinalIgnoreCase));
            PathFound |= match is not null;
            return match is null ? [] : [match];
        }

        /// <summary>Output nodes within the depth and node limits; counts what is left out.</summary>
        public List<object> Output(List<Node> nodes, int depth = 1)
        {
            var result = new List<object>();
            foreach (var n in nodes)
            {
                if (_shown >= Options.MaxNodes)
                {
                    Omitted += n.Count();
                    continue;
                }

                _shown++;
                var showChildren = Options.Depth is null || depth < Options.Depth;
                if (!showChildren)
                {
                    Omitted += n.Count() - 1;
                }

                var children = showChildren && n.Children.Count > 0 ? Output(n.Children, depth + 1) : null;
                var item = new Dictionary<string, object?>
                {
                    ["kind"] = n.Kind,
                    ["name"] = n.Name,
                    ["under"] = n.Under,
                    ["label"] = n.Label,
                    ["properties"] = n.Properties,
                    ["formula"] = n.Formula,
                    ["binding"] = n.Binding,
                    ["bindings"] = n.Bindings,
                    ["children"] = children is { Count: > 0 } ? children : null,
                    ["childCount"] = !showChildren && n.Children.Count > 0 ? n.Children.Count : null,
                };

                // Leave out empty values, so a big tree stays readable.
                result.Add(item.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value));
            }

            return result;
        }
    }

    private static Dictionary<string, string>? Properties(XElement? e, Context context)
    {
        if (e is null)
        {
            return null;
        }

        var result = new Dictionary<string, string>();
        foreach (var a in e.Attributes())
        {
            var name = XmlConvert.DecodeName(a.Name.LocalName);
            if (Hidden.Contains(name))
            {
                continue;
            }

            result[name] = name switch
            {
                "Multiplicity" => Multiplicity.GetValueOrDefault(a.Value, a.Value),
                "DelimiterType" => DelimiterType.GetValueOrDefault(a.Value, a.Value),
                "ReplicationDirection" => ReplicationDirection.GetValueOrDefault(a.Value, a.Value),
                _ => context.Label(a.Value)!,
            };
        }

        return result.Count > 0 ? result : null;
    }

    /// <summary>Label texts in the language, with en-us for labels that have no text in it.</summary>
    private static Dictionary<string, string> Labels(XElement root, string language)
    {
        var all = Child(Child(root, "Solution")?.Elements().FirstOrDefault(), "Labels")?.Descendants()
            .Where(e => Is(e, "ERLabel"))
            .Select(l => (Id: Attr(l, "LabelId"), Language: Attr(l, "LanguageId"), Value: Attr(l, "LabelValue")))
            .ToList() ?? [];
        return PickLanguage(all, language);
    }

    private static Dictionary<string, string> PickLanguage(List<(string? Id, string? Language, string? Value)> all, string language)
    {
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var lang in new[] { "en-us", language })
        {
            foreach (var (id, labelLanguage, value) in all)
            {
                if (id is not null && value is not null && string.Equals(labelLanguage, lang, StringComparison.OrdinalIgnoreCase))
                {
                    labels[id] = value;
                }
            }
        }

        return labels;
    }

    /// <summary>
    /// Adds the labels of the parent configurations (found through the index) that this
    /// file does not have. Its own labels win.
    /// </summary>
    /// <returns>Where labels came from, or null for a configuration without a parent.</returns>
    private static object? ParentLabels(ConfigurationInfo info, Dictionary<string, string> labels, DecompileOptions options)
    {
        var parent = info.Configuration.Parent;
        if (parent is null)
        {
            return null;
        }

        if (options.ParentFile is null)
        {
            return new { note = "The labels of parent configurations are not read: there is no configuration index. Run 'd365fo-er index add <folder>'." };
        }

        var sources = new List<object>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (parent is not null && sources.Count < 10 && seen.Add(parent.Id))
        {
            var file = options.ParentFile(parent.Id, parent.Version);
            if (file is null)
            {
                sources.Add(new { parent.Id, parent.Version, found = false });
                break;
            }

            var (parentLabels, next) = ReadSolutionLabels(file);
            var added = 0;
            foreach (var (id, value) in PickLanguage(parentLabels, options.Language))
            {
                if (labels.TryAdd(id, value))
                {
                    added++;
                }
            }

            sources.Add(new { parent.Id, parent.Version, found = true, file, added });
            parent = next;
        }

        return sources;
    }

    /// <summary>Reads the labels and the parent of a configuration; stops after the Solution element.</summary>
    private static (List<(string? Id, string? Language, string? Value)> Labels, VersionRef? Parent) ReadSolutionLabels(string path)
    {
        var labels = new List<(string?, string?, string?)>();
        VersionRef? parent = null;
        try
        {
            using var reader = XmlReader.Create(path, Settings);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "ERSolution" && parent is null)
                {
                    parent = VersionRef.Parse(reader.GetAttribute("Base"));
                }
                else if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "ERLabel")
                {
                    labels.Add((reader.GetAttribute("LabelId"), reader.GetAttribute("LanguageId"), reader.GetAttribute("LabelValue")));
                }
                else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "Solution")
                {
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is XmlException or IOException)
        {
            // A parent file that cannot be read gives no labels; the rest still works.
        }

        return (labels, parent);
    }

    // ------------------------------------------------------------------ XML helpers

    /// <summary>Loads a configuration file with <see cref="LoadLight(XmlReader)"/>.</summary>
    internal static XElement LoadLight(string path)
    {
        try
        {
            using var reader = XmlReader.Create(path, Settings);
            return LoadLight(reader);
        }
        catch (XmlException ex)
        {
            throw new ConfigurationReadException("INVALID_XML", $"File '{path}' is not valid XML: {ex.Message}");
        }
    }

    /// <summary>
    /// Loads the elements and attributes only. Formula trees (Expression) and text, such
    /// as embedded templates, are skipped: they can be most of a 30 MB file.
    /// </summary>
    internal static XElement LoadLight(XmlReader reader)
    {
        reader.MoveToContent();
        var root = new XElement(reader.LocalName);
        ReadAttributes(reader, root);
        if (reader.IsEmptyElement)
        {
            return root;
        }

        var stack = new Stack<XElement>();
        stack.Push(root);
        reader.Read();
        while (!reader.EOF && stack.Count > 0)
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                if (reader.LocalName == "Expression")
                {
                    // Keep only validation rules: they are stored in the formula tree.
                    var rules = ReadValidationRules(reader);
                    if (rules.HasElements)
                    {
                        stack.Peek().Add(rules);
                    }

                    continue;
                }

                var e = new XElement(reader.LocalName);
                ReadAttributes(reader, e);
                stack.Peek().Add(e);
                if (!reader.IsEmptyElement)
                {
                    stack.Push(e);
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement)
            {
                stack.Pop();
            }

            reader.Read();
        }

        return root;
    }

    /// <summary>
    /// Reads an Expression element and returns the validation rules in it, as
    /// ValidationRules/Rule(condition, message). Moves the reader past the element.
    /// </summary>
    private static XElement ReadValidationRules(XmlReader reader)
    {
        var rules = new XElement("ValidationRules");
        using (var tree = reader.ReadSubtree())
        {
            XElement? rule = null;
            string? host = null;
            while (tree.Read())
            {
                if (tree.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                switch (tree.LocalName)
                {
                    case "ERExpressionValidationCondition":
                        rule = new XElement("Rule");
                        rules.Add(rule);
                        break;
                    case "ConditionHost" or "MessageHost":
                        host = tree.LocalName == "ConditionHost" ? "condition" : "message";
                        break;
                    default:
                        if (rule is not null && host is not null && rule.Attribute(host) is null
                            && tree.GetAttribute("ExpressionAsString") is { } formula)
                        {
                            rule.SetAttributeValue(host, formula);
                        }

                        break;
                }
            }
        }

        // ReadSubtree leaves the reader on the end of Expression; move past it.
        reader.Read();
        return rules;
    }

    /// <summary>The validation rules of a binding: [{condition, message}], or null.</summary>
    internal static List<object>? Rules(XElement binding)
    {
        var rules = Child(binding, "ValidationRules")?.Elements()
            .Select(r => (object)new { condition = r.Attribute("condition")?.Value, message = r.Attribute("message")?.Value })
            .ToList();
        return rules is { Count: > 0 } ? rules : null;
    }

    private static void ReadAttributes(XmlReader reader, XElement e)
    {
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                e.Add(new XAttribute(XmlConvert.EncodeLocalName(reader.LocalName), reader.Value));
            }
            while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }
    }

    internal static string? Attr(XElement? e, string name) =>
        e?.Attribute(XmlConvert.EncodeLocalName(name))?.Value;

    internal static bool Is(XElement e, string name) => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase);

    internal static XElement? Child(XElement? e, string name) =>
        e?.Elements().FirstOrDefault(c => Is(c, name));

    // Inner components never hold a Delta (it is next to them), so all descendants count.
    internal static IEnumerable<XElement> Descendants(XElement e, string name) =>
        e.Descendants().Where(d => Is(d, name));

    /// <summary>The inner element of a component version: Version/Model|Mapping|Format/inner.</summary>
    internal static XElement? Inner(XElement version) =>
        version.Elements().FirstOrDefault(e => !Is(e, "Delta"))?.Elements().FirstOrDefault();

    internal static string? Ref(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        var comma = value.IndexOf(',');
        return (comma >= 0 ? value[..comma] : value).Trim().ToUpperInvariant();
    }
}
