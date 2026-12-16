using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using D365FO.Er.Cli.Configurations;

namespace D365FO.Er.Cli.Scaffolding;

public sealed class ScaffoldException(string code, string message, object? details = null) : Exception(message)
{
    public string Code { get; } = code;

    /// <summary>More facts for the JSON envelope (for example, the list of formula errors), or null.</summary>
    public object? Details { get; } = details;
}

/// <summary>What every scaffold command needs.</summary>
/// <param name="Name">The new configuration's name.</param>
/// <param name="Provider">The configuration provider (ER "vendor"). Use your active ER provider, so you can edit the configuration.</param>
/// <param name="ProviderUrl">The provider's internet address.</param>
/// <param name="Description">The configuration and version description.</param>
/// <param name="Countries">Country/region codes, comma-separated.</param>
/// <param name="Status">"completed" or "draft".</param>
/// <param name="Out">A file or a folder (a folder ends with a separator when it does not exist yet); null means the current folder.</param>
/// <param name="Language">The language of labels.</param>
/// <param name="DocumentType">A Print management document type (a PrintMgmtDocumentType value, such as
/// SalesOrderConfirmation), written as a business document type tag. Print management lists an ER
/// format for a document type only when its configuration has this tag.</param>
public sealed record ScaffoldOptions(
    string Name,
    string Provider,
    string? ProviderUrl = null,
    string? Description = null,
    string? Countries = null,
    string Status = "completed",
    string? Out = null,
    string Language = "en-us",
    string? DocumentType = null,
    bool Placeholders = true,
    bool KeepEmbeddedFonts = false);

/// <summary>
/// Writes new ER configuration files: a data model, a model mapping or a format for a
/// data model, or a configuration derived from another one. The shapes follow
/// Microsoft's exports (docs/er-xml/README.md); every new configuration is version 1.
/// </summary>
public static partial class Scaffolder
{
    /// <summary>How deep a format follows record fields (a record can hold itself).</summary>
    private const int MaxDepth = 8;

    [GeneratedRegex(@"\{?([0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12})\}?(,\d+)?")]
    private static partial Regex GuidRef();

    [GeneratedRegex(@"^@(?!GER_LABEL:)([A-Za-z]+[0-9]+|[A-Za-z][A-Za-z0-9_]*:[A-Za-z0-9_]+)$")]
    private static partial Regex AppLabel();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex PlainName();

    private static readonly Dictionary<string, string> FormatTypes = new()
    {
        ["xml"] = "ERComponentFormatTypeAttributeXML",
        ["text"] = "ERComponentFormatTypeAttributeText",
        ["json"] = "ERComponentFormatTypeAttributeJSON",
        ["word"] = "ERComponentFormatTypeAttributeWord",
    };

    // ------------------------------------------------------------------ data model

    public static object Model(ScaffoldOptions o, ModelSpec spec)
    {
        var modelId = NewId();
        var labels = new List<XElement>();

        string? Label(string id, string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            // An application label (@SYS123, @Module:Id) is a reference: ER looks it up at
            // run time in the user's language, so no ER label is written.
            if (AppLabel().IsMatch(text.Trim()))
            {
                return text.Trim();
            }

            labels.Add(El("ERLabel", ("LabelId", id), ("LabelValue", text), ("LanguageId", o.Language)));
            return "@GER_LABEL:" + id;
        }

        var descriptors = new List<XElement>();
        foreach (var r in spec.Records)
        {
            var items = r.Fields.Select(f => El("ERDataContainerDescriptorItem",
                ("Label", Label(LabelId(r.Name, f.Name), f.Label)), ("Name", f.Name),
                ("Type", f.Type.ToString(CultureInfo.InvariantCulture)), ("TypeDescriptor", f.Of)));
            descriptors.Add(El("ERDataContainerDescriptor", ("ID.", r.Name), ("IsRoot", r.Root ? "1" : null), ("Name", r.Name))
                .WithContents(items));
        }

        foreach (var e in spec.Enums)
        {
            var items = e.Values.Select(v => El("ERDataContainerDescriptorItem",
                ("Label", Label(LabelId(e.Name, v.Name), v.Label)), ("Name", v.Name)));
            descriptors.Add(El("ERDataContainerDescriptor", ("ID.", e.Name), ("IsEnum", "1"), ("Name", e.Name))
                .WithContents(items));
        }

        var model = El("ERDataModel", ("ID.", modelId), ("Name", o.Name)).WithContents(descriptors);
        var file = Write(o, parent: null, labels, [Version("ERDataModelVersion", "Model", modelId, model, o)]);
        return Result(file, o, null, [Component("DataModel", modelId, o.Name, null)], new
        {
            roots = spec.Records.Where(r => r.Root).Select(r => r.Name),
            records = spec.Records.Count,
            enums = spec.Enums.Count,
            fields = spec.Records.Sum(r => r.Fields.Count),
        });
    }

    // ------------------------------------------------------------------ model mapping

    public static object Mapping(ScaffoldOptions o, string modelFile, string? root, MappingSpec? spec = null, IAotTypes? aot = null)
    {
        var m = ReadModel(modelFile);
        var record = PickRoot(m, root);
        var mappingId = NewId();
        spec ??= new MappingSpec([], [], new Dictionary<string, Formulas.ErType>());

        var (items, bindings, errors, unbound) = MappingContent(spec, aot, ModelTypes(modelFile, record));
        if (errors.Count > 0)
        {
            throw new ScaffoldException("MAPPING_ERRORS",
                $"{errors.Count} data source(s) or binding(s) have errors. Nothing was written.", new { errors });
        }

        var mapping = El("ERModelMapping", ("ID.", mappingId), ("DataContainerDescriptor", record),
            ("Model", m.ModelId), ("ModelName", m.ModelName), ("ModelVersion", $"{m.ModelId},{m.ModelVersion}"), ("Name", o.Name));
        mapping.Add(
            new XElement("Binding", new XElement("ERDataContainerBinding").WithContents(bindings)),
            new XElement("Datasource", new XElement("ERModelDefinition", new XElement("PathsToCache", new XElement("ERPathsToCache")))
                .WithContents(items)),
            new XElement("Validations", new XElement("ERDataContainerBinding")));

        var file = Write(o, m.Parent, [], [Version("ERModelMappingVersion", "Mapping", mappingId, mapping, o)]);
        return Result(file, o, m.Parent, [Component("ModelMapping", mappingId, o.Name, null)], new
        {
            model = new { id = m.ModelId, name = m.ModelName, version = m.ModelVersion, root = record },
            datasources = items.Count,
            bindings = bindings.Count,
            unbound,
            note = spec.DataSources.Count == 0 && spec.Bindings.Count == 0
                ? "The mapping has no data sources and no bindings yet. Give them with --spec, or add them in the ER model mapping designer."
                : null,
        });
    }

    /// <summary>A mapping error: where (a data source or binding path), the code and the message.</summary>
    public sealed record MappingError(string At, string Code, string Message, string? Formula = null, int? Position = null);

    private static (List<XElement> Items, List<XElement> Bindings, List<MappingError> Errors, List<string> Unbound) MappingContent(
        MappingSpec spec, IAotTypes? aot, Dictionary<string, Formulas.ErType> modelTypes)
    {
        var resolver = new MappingTypeResolver(spec, aot);
        var errors = new List<MappingError>();
        var items = new List<XElement>();
        foreach (var d in spec.DataSources)
        {
            var at = "datasources/" + d.Path;
            XElement handler;
            switch (d.Kind)
            {
                case DataSourceKind.Container:
                    handler = new XElement("EREmptyContainerDataSourceHandler");
                    break;
                case DataSourceKind.Object:
                case DataSourceKind.Class:
                    if (aot is not null && aot.Class(d.Value!) is null)
                    {
                        errors.Add(new(at, "AOT_NOT_FOUND", $"d365fo does not know the class '{d.Value}'."));
                    }

                    handler = d.Kind == DataSourceKind.Object
                        ? El("ERObjectDataSourceHandler", ("ClassName", d.Value), ("SRSAttributeSupport", d.Rdp ? "1" : null))
                        : El("ERClassDataSourceHandler", ("ClassName", d.Value));
                    break;
                case DataSourceKind.Table:
                case DataSourceKind.TableRecords:
                    if (aot is not null && aot.Table(d.Value!) is null)
                    {
                        errors.Add(new(at, "AOT_NOT_FOUND", $"d365fo does not know the table '{d.Value}'."));
                    }

                    handler = d.Kind == DataSourceKind.Table
                        ? El("ERTableDataSource", ("Table", d.Value))
                        : El("ERTableDataSourceHandler", ("AskForQuery", d.AskForQuery ? "1" : null),
                            ("IsCrossCompany", d.CrossCompany ? "1" : null), ("Table", d.Value));
                    break;
                case DataSourceKind.Enum:
                    handler = El("EREnumDataSourceHandler", ("EnumName", d.Value));
                    break;
                case DataSourceKind.Formula:
                    handler = El("ERModelExpressionItem", ("ExpressionAsString", d.Value), ("SyntaxVersion", "1"));
                    try
                    {
                        handler.Add(resolver.Compile(d).Expression());
                    }
                    catch (Formulas.FormulaException ex)
                    {
                        errors.Add(new(at, ex.Code, ex.Message, d.Value, ex.Position >= 0 ? ex.Position : null));
                    }

                    break;
                default:
                    handler = GroupBy(d, resolver, errors, at);
                    break;
            }

            items.Add(El("ERModelItemDefinition", ("ParentPath", d.Parent)).With(
                new XElement("ValueDefinition", El("ERModelItemValueDefinition", ("Name", d.Name)).With(new XElement("ValueSource", handler)))));
        }

        var bindings = new List<XElement>();
        var bound = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, text) in spec.Bindings)
        {
            var at = "bindings/" + path;
            if (!modelTypes.TryGetValue("model/" + path, out var target))
            {
                errors.Add(new(at, "PATH_NOT_FOUND", $"'{path}' is not a field of the data model (from the root record)."));
                continue;
            }

            bound.Add(path);
            var binding = El("ERDataContainerPathBinding", ("ExpressionAsString", text), ("Path", path), ("SyntaxVersion", "1"));
            try
            {
                binding.Add(new Formulas.FormulaCompiler(resolver).Compile(text, SlotFor(target)).Expression());
                bindings.Add(binding);
            }
            catch (Formulas.FormulaException ex)
            {
                errors.Add(new(at, ex.Code, ex.Message, text, ex.Position >= 0 ? ex.Position : null));
            }
        }

        // Model fields with no binding: a record or list is "bound" when one of its fields is.
        var unbound = modelTypes.Keys.Where(k => k != "model").Select(k => k["model/".Length..])
            .Where(p => !bound.Contains(p) && !bound.Any(b => b.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase)))
            .Where(p => modelTypes["model/" + p] is not (Formulas.ErType.Record or Formulas.ErType.RecordList))
            .ToList();
        return (items, bindings, errors, unbound);
    }

    private static XElement GroupBy(DataSourceSpec d, MappingTypeResolver resolver, List<MappingError> errors, string at)
    {
        var list = MappingTypeResolver.Split(d.Value!);
        if (resolver.Resolve(list) != Formulas.ErType.RecordList)
        {
            errors.Add(new(at, "NOT_A_LIST", $"'{d.Value}' is not a record list that the spec or d365fo can type."));
        }

        string FieldPath(string field)
        {
            var path = d.Value + "/" + field;
            if (resolver.Resolve([.. list, .. MappingTypeResolver.Split(field)]) is null)
            {
                errors.Add(new(at, "UNKNOWN_PATH", $"'{field}' is not a field of '{d.Value}'."));
            }

            return path;
        }

        var aggregations = d.Aggregations!.Select(a => El("ERModelGroupByAggregation", ("FieldPath", FieldPath(a.Field)),
            ("Name", a.Name),
            ("SelectionField", MappingSpec.AggregationCodes[a.Function].ToString(System.Globalization.CultureInfo.InvariantCulture))));
        var fields = d.GroupFields!.Select(f => El("ERModelGroupByFieldReference", ("FieldPath", FieldPath(f))));
        return El("ERModelGroupByFunction", ("ListToGroup", d.Value)).With(
            new XElement("Aggregations", new XElement("ERModelGroupByAggregations").WithContents(aggregations)),
            new XElement("GroupedFields", new XElement("ERModelGroupByFieldReferences").WithContents(fields)));
    }

    /// <summary>The compiler slot type for a model field type.</summary>
    private static Formulas.SlotType? SlotFor(Formulas.ErType type) => type switch
    {
        Formulas.ErType.Boolean => Formulas.SlotType.Boolean,
        Formulas.ErType.String => Formulas.SlotType.String,
        Formulas.ErType.Real => Formulas.SlotType.Real,
        Formulas.ErType.Integer => Formulas.SlotType.Integer,
        Formulas.ErType.Int64 => Formulas.SlotType.Int64,
        Formulas.ErType.Date => Formulas.SlotType.Date,
        Formulas.ErType.DateTime => Formulas.SlotType.DateTime,
        Formulas.ErType.Enum => Formulas.SlotType.Enum,
        Formulas.ErType.Guid => Formulas.SlotType.Guid,
        Formulas.ErType.Record => Formulas.SlotType.Record,
        Formulas.ErType.RecordList => Formulas.SlotType.List,
        Formulas.ErType.Container => Formulas.SlotType.Container,
        _ => null,
    };

    // ------------------------------------------------------------------ format

    public static object Format(ScaffoldOptions o, string modelFile, string? root, string type, string? fileName, string? footer = null)
    {
        if (!FormatTypes.TryGetValue(type, out var formatType))
        {
            throw new ScaffoldException("INVALID_ARGUMENT", "--type must be 'xml', 'text', 'json' or 'word'.");
        }

        if (footer is not null && type != "word")
        {
            throw new ScaffoldException("INVALID_ARGUMENT", "--footer is only for --type word.");
        }

        var m = ReadModel(modelFile);
        var record = PickRoot(m, root);
        var formatId = NewId();
        var mappingId = NewId();

        var bindings = new List<XElement>();
        var unbound = new List<object>();
        var skipped = new List<object>();
        var fileComponent = El("ERTextFormatFileComponent", ("ID.", NewElementId()), ("Encoding", "utf-8"), ("Name", fileName ?? o.Name));
        fileComponent.Add(
            new XElement("ExtensionParameters", new XElement("ERFileExtensionParameters")),
            new XElement("FormattingParameters", new XElement("ERFormattingParameters")));

        var elements = 1;
        byte[]? docx = null;
        var templateName = SafeFileName(fileName ?? o.Name) + ".docx";
        if (type == "word")
        {
            (fileComponent, docx, var count) = WordFileComponent(m, record, fileName ?? o.Name, o.Name, templateName, footer, bindings, unbound, skipped,
                o.Placeholders, o.KeepEmbeddedFonts);
            elements = 1 + count;
        }
        else if (type == "xml")
        {
            var top = El("ERTextFormatXMLElement", ("ID.", NewElementId()), ("Name", XmlName(record)));
            var builder = new XmlBuilder(m, bindings, unbound, skipped);
            builder.AddFields(top, record, ["model"], [record], 1);
            fileComponent.WithContents([top]);
            elements = 2 + builder.Elements;
        }

        var format = El("ERTextFormat", ("ID.", formatId), ("Name", o.Name), ("Type", formatType));
        format.Add(
            new XElement("EnumList", new XElement("EREnumDefinitionList")),
            new XElement("Root", fileComponent),
            new XElement("TransformationRepository", new XElement("ERNamedTransformationsRepository")));

        var formatMapping = El("ERFormatMapping", ("ID.", mappingId), ("Format", formatId), ("FormatVersion", formatId + ",1"), ("Name", o.Name));
        formatMapping.Add(
            new XElement("Binding", new XElement("ERFormatBinding").WithContents(bindings)),
            new XElement("Datasource", new XElement("ERModelDefinition",
                new XElement("PathsToCache", new XElement("ERPathsToCache")),
                new XElement("Contents.", new XElement("ERModelItemDefinition", new XElement("ValueDefinition",
                    El("ERModelItemValueDefinition", ("Name", "model")).WithChild("ValueSource",
                        El("ERModelDataSourceHandler", ("DataContainerDescriptorName", record),
                            ("ModelGuid", m.ModelId.ToLowerInvariant()),
                            ("RevisionNumber", m.ModelVersion.ToString(CultureInfo.InvariantCulture))))))))));

        var file = Write(o, m.Parent, [],
        [
            Version("ERFormatVersion", "Format", formatId, format, o),
            Version("ERFormatMappingVersion", "Mapping", mappingId, formatMapping, o),
        ]);

        // The template also goes next to the file, to open in Word.
        string? template = null;
        if (docx is not null)
        {
            template = Path.ChangeExtension(file.Path, null) + ".docx";
            File.WriteAllBytes(template, docx);
        }

        return Result(file, o, m.Parent,
            [Component("Format", formatId, o.Name, null), Component("FormatMapping", mappingId, o.Name, null)], new
            {
                template,
                model = new { id = m.ModelId, name = m.ModelName, version = m.ModelVersion, root = record },
                type,
                elements,
                bindings = bindings.Count,
                unbound,
                skipped,
                note = type switch
                {
                    "xml" => "One XML element for each model field, bound to the field. Rename, remove and reorder elements in the ER format designer.",
                    "word" => "One Word content control for each model field, bound to it; a list is a table with a repeating row. "
                        + "The template is stored in the format and written next to it. Change its layout in Word, then import it in the ER format designer (Attachments).",
                    _ => "The format has an empty file. Add its elements in the ER format designer.",
                },
            });
    }

    /// <summary>Builds the XML elements of a format from model records, with their bindings.</summary>
    private sealed class XmlBuilder(ModelInfo m, List<XElement> bindings, List<object> unbound, List<object> skipped)
    {
        public int Elements { get; private set; }

        public void AddFields(XElement parent, string record, List<string> path, List<string> records, int depth)
        {
            var children = new List<XElement>();
            foreach (var f in m.Records.GetValueOrDefault(record) ?? [])
            {
                var fieldPath = path.Append(f.Name).ToList();
                var element = El("ERTextFormatXMLElement", ("ID.", NewElementId()), ("Multiplicity", f.Type switch
                {
                    10 => "10",
                    11 => "200",
                    _ => null,
                }), ("Name", XmlName(f.Name)));
                Elements++;

                if (f.Type is 10 or 11)
                {
                    if (depth >= MaxDepth || records.Contains(f.Of!, StringComparer.OrdinalIgnoreCase))
                    {
                        skipped.Add(new { field = Dotted(fieldPath), record = f.Of, reason = "The record is already above this field, or the tree is too deep." });
                        Elements--;
                        continue;
                    }

                    if (f.Type == 11)
                    {
                        Bind(element, "ERExpressionListItemValue", fieldPath);
                    }

                    AddFields(element, f.Of!, fieldPath, [.. records, f.Of!], depth + 1);
                    children.Add(element);
                    continue;
                }

                (string Element, string? Node, (string, string?)[] Attributes) leaf = f.Type switch
                {
                    6 => ("ERTextFormatString", "ERExpressionStringItemValue", []),
                    5 => ("ERTextFormatNumeric", "ERExpressionRealItemValue", []),
                    4 => ("ERTextFormatNumeric", "ERExpressionIntItemValue", [("Type", "2")]),
                    3 => ("ERTextFormatNumeric", "ERExpressionInt64ItemValue", [("Type", "1")]),
                    7 => ("ERTextFormatDate", "ERExpressionDateItemValue", [("DateFormat", "yyyy-MM-dd")]),
                    14 => ("ERTextFormatDate", "ERExpressionDateTimeItemValue", [("DateFormat", "yyyy-MM-ddTHH:mm:ss"), ("Type", "1")]),
                    _ => ("ERTextFormatString", null, []),
                };
                var (valueElement, node, attributes) = leaf;

                var value = El(valueElement, [("ID.", NewElementId()), .. attributes, ("Name", XmlName(f.Name) + "Value")]);
                Elements++;
                element.WithContents([value]);
                if (node is null)
                {
                    unbound.Add(new
                    {
                        field = Dotted(fieldPath),
                        type = TypeName(f.Type),
                        hint = f.Type == 1
                            ? $"Bind a text formula, for example IF({Dotted(fieldPath)}, \"true\", \"false\")."
                            : "Bind a formula that gives text, in the ER format designer.",
                    });
                }
                else
                {
                    Bind(value, node, fieldPath);
                }

                children.Add(element);
            }

            parent.WithContents(children);
        }

        private void Bind(XElement element, string node, List<string> path) =>
            bindings.Add(El("ERFormatComponentPropertyBinding", ("Component", Attr(element, "ID.")), ("ExpressionAsString", Dotted(path)))
                .WithChild("Expression", El(node, ("ItemPath", string.Join('/', path)))));
    }

    // ------------------------------------------------------------------ derive

    /// <summary>A new configuration under <paramref name="sourceFile"/>, with each of its components derived.</summary>
    public static object Derive(ScaffoldOptions o, string sourceFile)
    {
        var doc = Load(sourceFile);
        var root = doc.Root!;
        var solution = root.Element("Solution")?.Element("ERSolution")
            ?? throw new ScaffoldException("NOT_ER_CONFIGURATION", $"File '{sourceFile}' is not an exported ER configuration.");
        var parent = new ParentInfo(Attr(solution, "ID.")!.ToUpperInvariant(), Attr(solution, "Name") ?? "",
            Number(root), Attr(root, "PublicVersionNumber"));

        var versions = root.Element("Contents.")?.Elements().ToList() ?? [];
        var known = new[] { "ERDataModelVersion", "ERModelMappingVersion", "ERFormatVersion", "ERFormatMappingVersion" };
        string? Kind(XElement v) => known.FirstOrDefault(k => k.Equals(v.Name.LocalName, StringComparison.OrdinalIgnoreCase));
        var other = versions.FirstOrDefault(v => Kind(v) is null);
        if (other is not null)
        {
            throw new ScaffoldException("NOT_SUPPORTED", $"'{other.Name.LocalName}' components cannot be derived yet.");
        }

        if (versions.Count == 0)
        {
            throw new ScaffoldException("NOT_SUPPORTED", "The configuration has no components to derive.");
        }

        // New GUIDs for the components; references to them inside the file follow.
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in versions)
        {
            var oldId = Decompiler.Ref(Attr(v, "ID."))!.Trim('{', '}');
            ids[oldId] = NewId().Trim('{', '}');
        }

        var oneOfKind = versions.GroupBy(v => Kind(v)!).ToDictionary(g => g.Key, g => g.Count() == 1);
        var components = new List<object>();
        var newVersions = new List<XElement>();
        foreach (var v in versions)
        {
            var copy = new XElement(v);
            copy.Elements("Delta").Remove();
            var inner = Decompiler.Inner(copy)
                ?? throw new ScaffoldException("NOT_ER_CONFIGURATION", $"The {v.Name.LocalName} has no content.");
            var baseRef = $"{Attr(inner, "ID.")!.ToUpperInvariant()},{Number(v)}";
            var name = Attr(inner, "Name");

            Renumber(copy, ids);
            var newId = Attr(inner, "ID.")!;
            SetAttr(copy, "ID.", newId + ",1");
            SetAttr(copy, "Number", "1");
            SetAttr(copy, "DateTime", Now());
            SetAttr(copy, "Description", o.Description ?? "Derived by d365fo-er scaffold");
            // The export writes Base right after ID.
            var attributes = inner.Attributes().Where(a => a.Name.LocalName is not ("ID." or "Base")).ToList();
            inner.ReplaceAttributes(new XAttribute("ID.", newId), new XAttribute("Base", baseRef), attributes);

            // Microsoft's derived formats, format mappings and data models take the configuration's
            // name (1,393 of 1,467); derived model mappings keep theirs (565 of 565): one per model root.
            var kind = Kind(v)![2..^"Version".Length];
            if (kind != "ModelMapping" && oneOfKind[Kind(v)!])
            {
                SetAttr(inner, "Name", o.Name);
                name = o.Name;
            }

            newVersions.Add(copy);
            components.Add(Component(kind, newId, name, baseRef));
        }

        var countries = o.Countries ?? Attr(solution, "CountryRegionCodes");
        var file = Write(o with { Countries = countries }, parent, [], newVersions);
        return Result(file, o, parent, components, new
        {
            derivedFrom = new { file = Path.GetFullPath(sourceFile), id = parent.Id, name = parent.Name, version = parent.Version },
            note = "Each component is derived from the same component of the parent, with all its content and no changes yet.",
        });
    }

    /// <summary>Replaces the component GUIDs (and "{GUID},N" references to them) in all attributes.</summary>
    private static void Renumber(XElement e, Dictionary<string, string> ids)
    {
        foreach (var a in e.DescendantsAndSelf().SelectMany(x => x.Attributes()))
        {
            if (a.Value.Length < 36)
            {
                continue;
            }

            a.Value = GuidRef().Replace(a.Value, match =>
                ids.TryGetValue(match.Groups[1].Value, out var id)
                    ? "{" + id + "}" + (match.Groups[2].Success ? ",1" : "")
                    : match.Value);
        }
    }

    // ------------------------------------------------------------------ reading a data model

    private sealed record ModelField(string Name, int Type, string? Of);

    private sealed record ParentInfo(string Id, string Name, int Version, string? PublicVersion);

    private sealed record ModelInfo(
        ParentInfo Parent,
        string ModelId,
        string ModelName,
        int ModelVersion,
        List<string> Roots,
        Dictionary<string, List<ModelField>> Records);

    private static ModelInfo ReadModel(string path)
    {
        var doc = Load(path);
        var root = doc.Root!;
        var solution = root.Element("Solution")?.Element("ERSolution");
        var version = root.Element("Contents.")?.Elements("ERDataModelVersion").FirstOrDefault();
        var model = version is null ? null : Decompiler.Inner(version);
        if (solution is null || model is null)
        {
            throw new ScaffoldException("NOT_A_DATA_MODEL", $"File '{path}' is not an exported ER data model configuration.");
        }

        var records = new Dictionary<string, List<ModelField>>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<string>();
        foreach (var d in model.Element("Contents.")?.Elements("ERDataContainerDescriptor") ?? [])
        {
            var name = Attr(d, "Name") ?? "";
            if (Attr(d, "IsEnum") == "1")
            {
                continue;
            }

            if (Attr(d, "IsRoot") == "1")
            {
                roots.Add(name);
            }

            records[name] = (d.Element("Contents.")?.Elements("ERDataContainerDescriptorItem") ?? [])
                .Select(i => new ModelField(Attr(i, "Name") ?? "",
                    int.TryParse(Attr(i, "Type"), out var t) ? t : 0, Attr(i, "TypeDescriptor")))
                .ToList();
        }

        return new ModelInfo(
            new ParentInfo(Attr(solution, "ID.")!.ToUpperInvariant(), Attr(solution, "Name") ?? "", Number(root), Attr(root, "PublicVersionNumber")),
            Decompiler.Ref(Attr(model, "ID."))!, Attr(model, "Name") ?? "", Number(version!), roots, records);
    }

    /// <summary>
    /// The types of the paths that a format or mapping reaches through a data model data
    /// source: "model/Lines/Amount" → Real. Records and lists are followed to <see cref="MaxDepth"/>.
    /// </summary>
    public static Dictionary<string, Formulas.ErType> ModelTypes(string modelFile, string? root, string sourceName = "model")
    {
        var m = ReadModel(modelFile);
        var types = new Dictionary<string, Formulas.ErType> { [sourceName] = Formulas.ErType.Record };
        void Walk(string record, string path, int depth)
        {
            if (depth > MaxDepth || !m.Records.TryGetValue(record, out var fields))
            {
                return;
            }

            foreach (var f in fields)
            {
                var fieldPath = path + "/" + f.Name.Replace("/", "\\/");
                types[fieldPath] = (Formulas.ErType)f.Type;
                if (f.Type is 10 or 11 && f.Of is not null)
                {
                    Walk(f.Of, fieldPath, depth + 1);
                }
            }
        }

        Walk(PickRoot(m, root), sourceName, 1);
        return types;
    }

    private static string PickRoot(ModelInfo m, string? root)
    {
        // Microsoft's formats also use records that are not marked as roots (165 of 1,652
        // model data sources), so any record of the model can be the root.
        if (root is not null)
        {
            return m.Records.Keys.FirstOrDefault(r => r.Equals(root, StringComparison.OrdinalIgnoreCase))
                ?? throw new ScaffoldException("ROOT_NOT_FOUND",
                    $"The data model has no record '{root}'. Its root records are: {string.Join(", ", m.Roots)}.");
        }

        return m.Roots.Count switch
        {
            1 => m.Roots[0],
            0 => throw new ScaffoldException("ROOT_NOT_FOUND", "The data model has no root record."),
            _ => throw new ScaffoldException("ROOT_REQUIRED",
                $"The data model has {m.Roots.Count} root records. Choose one with --root: {string.Join(", ", m.Roots)}."),
        };
    }

    // ------------------------------------------------------------------ writing the file

    private static XElement Version(string element, string holder, string id, XElement inner, ScaffoldOptions o) =>
        El(element, ("ID.", id + ",1"), ("DateTime", Now()), ("Description", o.Description ?? "Created by d365fo-er scaffold"), ("Number", "1"))
            .WithChild(holder, inner);

    private static (string Path, string Id) Write(ScaffoldOptions o, ParentInfo? parent, List<XElement> labels, List<XElement> versions)
    {
        var solutionId = NewId();
        var solution = El("ERSolution", ("ID.", solutionId),
            ("Base", parent is null ? null : $"{parent.Id},{parent.Version}"),
            ("CountryRegionCodes", string.IsNullOrWhiteSpace(o.Countries) ? null : o.Countries),
            ("Description", o.Description), ("Name", o.Name));
        if (labels.Count > 0)
        {
            solution.Add(new XElement("Labels", new XElement("ERClassList").WithContents(labels)));
        }

        if (o.DocumentType is { } documentType)
        {
            solution.Add(new XElement("Tags", new XElement("ERClassList")
                .WithContents([El("ERBusinessDocumentTypeTag", ("TagId", documentType))])));
        }

        solution.Add(new XElement("Vendor", El("ERVendor", ("Name", o.Provider), ("Url", o.ProviderUrl))));
        solution.WithContents(versions.Select(v => El("Ref.", ("ID.", Decompiler.Ref(Attr(v, "ID."))))));

        var root = El("ERSolutionVersion", ("DateTime", Now()), ("Description", o.Description ?? "Created by d365fo-er scaffold"),
            ("Number", "1"), ("PublicVersionNumber", PublicVersion(parent)), ("VersionStatus", o.Status == "draft" ? "0" : "1"));
        root.Add(new XElement("Solution", solution));
        root.WithContents(versions);

        var path = OutputPath(o, solutionId);
        var settings = new XmlWriterSettings { Indent = true, IndentChars = "  ", Encoding = new UTF8Encoding(false) };
        using (var writer = XmlWriter.Create(path, settings))
        {
            new XDocument(new XDeclaration("1.0", "utf-8", null), root).Save(writer);
        }

        return (path, solutionId);
    }

    private static string PublicVersion(ParentInfo? parent) =>
        parent is null ? "1" : $"{parent.PublicVersion ?? parent.Version.ToString(CultureInfo.InvariantCulture)}.1";

    private static string OutputPath(ScaffoldOptions o, string solutionId)
    {
        var fileName = $"{SafeFileName(o.Name)} {solutionId.Trim('{', '}')},1.xml";
        string path;
        if (o.Out is null)
        {
            path = Path.GetFullPath(fileName);
        }
        else if (Directory.Exists(o.Out) || o.Out.EndsWith('/') || o.Out.EndsWith('\\'))
        {
            Directory.CreateDirectory(o.Out);
            path = Path.GetFullPath(Path.Combine(o.Out, fileName));
        }
        else
        {
            path = Path.GetFullPath(o.Out);
            var folder = Path.GetDirectoryName(path);
            if (folder is not null && !Directory.Exists(folder))
            {
                throw new ScaffoldException("FOLDER_NOT_FOUND", $"The folder '{folder}' does not exist.");
            }
        }

        return File.Exists(path)
            ? throw new ScaffoldException("FILE_EXISTS", $"'{path}' exists. Give another --out, or remove the file first.")
            : path;
    }

    private static object Result((string Path, string Id) file, ScaffoldOptions o, ParentInfo? parent, List<object> components, object details) => new
    {
        file = file.Path,
        configuration = new
        {
            name = o.Name,
            id = file.Id,
            version = 1,
            publicVersion = PublicVersion(parent),
            status = o.Status == "draft" ? "Draft" : "Completed",
            provider = o.Provider,
            parent = parent is null ? null : new { id = parent.Id, name = parent.Name, version = parent.Version },
        },
        components,
        details,
    };

    private static object Component(string kind, string id, string? name, string? derivedFrom) =>
        new { kind, id, name, version = 1, derivedFrom };

    // ------------------------------------------------------------------ helpers

    private static XDocument Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new ScaffoldException("FILE_NOT_FOUND", $"File '{path}' does not exist.");
        }

        try
        {
            using var reader = XmlReader.Create(path, Decompiler.Settings);
            var doc = XDocument.Load(reader);
            return doc.Root?.Name.LocalName == "ERSolutionVersion"
                ? doc
                : throw new ScaffoldException("NOT_ER_CONFIGURATION", $"File '{path}' is not an exported ER configuration.");
        }
        catch (XmlException ex)
        {
            throw new ScaffoldException("INVALID_XML", $"File '{path}' is not valid XML: {ex.Message}");
        }
    }

    /// <summary>An element with attributes: "ID." first, then the others by name (as the ER export writes them). Null values are left out.</summary>
    private static XElement El(string name, params (string Name, string? Value)[] attributes)
    {
        var e = new XElement(name);
        foreach (var (n, v) in attributes.Where(a => a.Value is not null)
                     .OrderBy(a => a.Name == "ID." ? 0 : 1).ThenBy(a => a.Name, StringComparer.Ordinal))
        {
            e.SetAttributeValue(n, v);
        }

        return e;
    }

    private static XElement WithContents(this XElement e, IEnumerable<XElement> children)
    {
        var list = children.ToList();
        if (list.Count > 0)
        {
            e.Add(new XElement("Contents.", list));
        }

        return e;
    }

    private static XElement With(this XElement e, params XElement[] children)
    {
        e.Add(children);
        return e;
    }

    private static XElement WithChild(this XElement e, string holder, XElement child)
    {
        e.Add(new XElement(holder, child));
        return e;
    }

    private static string? Attr(XElement? e, string name) => e?.Attribute(name)?.Value;

    private static void SetAttr(XElement e, string name, string value) => e.SetAttributeValue(name, value);

    private static int Number(XElement e) => int.TryParse(Attr(e, "Number"), out var n) ? n : 0;

    private static string NewId() => "{" + Guid.NewGuid().ToString().ToUpperInvariant() + "}";

    /// <summary>Format elements have lower-case GUIDs in the exports.</summary>
    private static string NewElementId() => "{" + Guid.NewGuid() + "}";

    private static string Now() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    private static string LabelId(string record, string field) =>
        new string($"{record}_{field}".Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray());

    /// <summary>An XML tag name from a model name: characters that XML does not allow become '_'.</summary>
    public static string XmlName(string name)
    {
        var chars = name.Select((c, i) => XmlConvert.IsNCNameChar(c) && (i > 0 || XmlConvert.IsStartNCNameChar(c)) ? c : '_').ToArray();
        return chars.Length == 0 ? "_" : new string(chars);
    }

    /// <summary>A model path as formula text: model.Lines.Amount, with names quoted where needed.</summary>
    public static string Dotted(IEnumerable<string> path) =>
        string.Join('.', path.Select(p => PlainName().IsMatch(p) ? p : "'" + p.Replace("'", "''") + "'"));

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
    }

    private static string TypeName(int type) =>
        ModelSpec.Types.FirstOrDefault(t => t.Value == type).Key ?? type.ToString(CultureInfo.InvariantCulture);
}
