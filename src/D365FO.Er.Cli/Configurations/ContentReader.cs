using System.Text.RegularExpressions;
using System.Xml;

namespace D365FO.Er.Cli.Configurations;

/// <summary>A field of a data model record, or a value of a model enumeration.</summary>
/// <param name="Record">The record (or enumeration) name.</param>
/// <param name="Type">Boolean, String, Record list, ... or EnumValue.</param>
/// <param name="TypeDescriptor">For a record, record list or enum field: the record or enum it uses.</param>
public sealed record ModelField(string Record, string Name, string? Type, string? TypeDescriptor, bool RecordIsRoot);

/// <summary>A named format element. Path is the names from the format root, joined with '/'.</summary>
/// <param name="Parent">The index (in the component's Elements) of the nearest named parent element.</param>
/// <param name="Kind">The element name without "ERTextFormat": XMLElement, ExcelCell, String, ...</param>
/// <param name="Name">The element name; for Excel elements without a name, the range or sheet name.</param>
/// <param name="Detail">Excel range, sheet, file encoding, or a fixed value.</param>
public sealed record FormatElement(int? Parent, string Kind, string Name, string Path, string? Detail);

/// <summary>A data source of a model mapping or format mapping.</summary>
/// <param name="Kind">The handler without "ER" and "DataSourceHandler": Table, Class, ModelExpressionItem, ...</param>
/// <param name="Target">The table, class, enum, EDT, model enum or format enum it uses, if any.</param>
/// <param name="Expression">The formula of a calculated field or parameter.</param>
public sealed record DataSourceItem(string Path, string Kind, string? Target, string? Expression);

/// <summary>A binding of a mapping: a formula that gives a model field or a format element its value.</summary>
/// <param name="Kind">Format (format mapping), Model (model mapping) or Validation.</param>
/// <param name="Target">The model path, or the path of the format element (when the format is in the same file).</param>
/// <param name="Property">The format element property, for example FileName; null for the value.</param>
public sealed record BindingItem(string Kind, string? Target, string? TargetId, string? Property, string Expression);

/// <summary>The content of one component, in file order (the same order as ConfigurationInfo.Components).</summary>
public sealed class ComponentContent
{
    public List<ModelField> Fields { get; } = [];
    public List<FormatElement> Elements { get; } = [];
    public List<DataSourceItem> DataSources { get; } = [];
    public List<BindingItem> Bindings { get; } = [];
}

/// <summary>
/// Reads the content of the components in one exported ER configuration: model fields,
/// format elements, data sources and bindings. Content under Delta is not read, because
/// a derived component also holds its full content. See docs/er-xml/README.md.
/// </summary>
public static partial class ContentReader
{
    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreWhitespace = true,
        IgnoreProcessingInstructions = true,
    };

    // ERDataContainerDescriptorItem/@Type, engine enum LFDataItemType.
    private static readonly Dictionary<string, string> TypeNames = new()
    {
        ["0"] = "Void", ["1"] = "Boolean", ["2"] = "Guid", ["3"] = "Int64", ["4"] = "Integer", ["5"] = "Real",
        ["6"] = "String", ["7"] = "Date", ["8"] = "Time", ["9"] = "Enum", ["10"] = "Record",
        ["11"] = "Record list", ["13"] = "Container", ["14"] = "DateTime",
    };

    /// <summary>The name of an ERDataContainerDescriptorItem/@Type code: 6 → String.</summary>
    internal static string? TypeName(string? type) => type is null ? null : TypeNames.GetValueOrDefault(type, type);

    // The handler attribute that names what a data source uses.
    private static readonly string[] TargetAttributes =
        ["Table", "ClassName", "EnumName", "ExtendedDataTypeName", "ModelEnumName", "FormatEnum", "ListToGroup",
         "DataContainerDescriptorName", "FormatGUID", "ItemType"];

    public static List<ComponentContent> Read(string path)
    {
        using var reader = XmlReader.Create(path, Settings);
        var state = new State();
        var stack = new List<string>();

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                var name = reader.LocalName;
                state.OnElement(reader, stack, name);
                if (reader.IsEmptyElement)
                {
                    state.OnEnd(stack.Count);
                }
                else
                {
                    stack.Add(name);
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement)
            {
                stack.RemoveAt(stack.Count - 1);
                state.OnEnd(stack.Count);
            }
        }

        return state.Finish();
    }

    /// <summary>
    /// The functions that a formula calls, in upper case: IF, FILTER, FORMAT, ... Method calls
    /// on data sources (model.$Calc(), Table.find()) are not counted.
    /// </summary>
    public static IEnumerable<string> Functions(string? expression)
    {
        if (string.IsNullOrEmpty(expression))
        {
            yield break;
        }

        var code = QuotedPattern().Replace(expression, " ");
        foreach (Match m in FunctionPattern().Matches(code))
        {
            yield return m.Groups[1].Value.ToUpperInvariant();
        }
    }

    // "text" (with "" inside) and 'quoted name'.
    [GeneratedRegex("\"(?:[^\"]|\"\")*\"|'[^']*'")]
    private static partial Regex QuotedPattern();

    // A name followed by '(' that is not after '.', '$', '@' or another name character.
    [GeneratedRegex(@"(?<![\w.$@])([A-Za-z_][A-Za-z0-9_]*)\s*\(")]
    private static partial Regex FunctionPattern();

    /// <summary>"Enabled" bindings to a fixed true or false are noise: 98% of all bindings.</summary>
    private static bool IsConstantEnabled(string? property, string expression) =>
        string.Equals(property, "Enabled", StringComparison.OrdinalIgnoreCase)
        && (expression.Trim().Equals("false", StringComparison.OrdinalIgnoreCase)
            || expression.Trim().Equals("true", StringComparison.OrdinalIgnoreCase));

    private sealed class State
    {
        private readonly List<ComponentContent> _components = [];
        private ComponentContent? _current;
        private int _componentDepth = -1;
        private int _deltaDepth = -1;

        // Data model.
        private (string Name, bool IsRoot, bool IsEnum)? _record;

        // Format elements under Root: element GUID → (path, kind), for the bindings of the same file.
        private readonly Dictionary<string, (string Path, string Kind)> _elementPaths = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(int Depth, string Path, int? Index)> _elementStack = [];
        private int _rootDepth = -1;
        private readonly List<(ComponentContent Component, string FormatId, List<(BindingItem Binding, string ComponentId)> Bindings)> _pendingFormatBindings = [];
        private string? _formatId;
        private (string FormatId, List<(BindingItem, string)> Bindings)? _formatMapping;

        // Data sources: one item at a time, with its name and its handler.
        private readonly List<(int Depth, string? ParentPath, string? Name, string? Kind, string? Target, string? Expression)> _sources = [];

        public void OnElement(XmlReader reader, List<string> stack, string name)
        {
            var depth = stack.Count;

            // ERSolutionVersion/Contents./<component version>
            if (depth == 2 && stack[1] == "Contents.")
            {
                _current = new ComponentContent();
                _components.Add(_current);
                _componentDepth = depth;
                _formatId = null;
                _formatMapping = null;
                return;
            }

            if (_current is null || _deltaDepth >= 0)
            {
                return;
            }

            if (name.Equals("Delta", StringComparison.OrdinalIgnoreCase) && depth == _componentDepth + 1)
            {
                _deltaDepth = depth;
                return;
            }

            // Element names vary in case between exports (ERTextFormat, ErTextFormat).
            switch (name.ToUpperInvariant())
            {
                case "ERDATACONTAINERDESCRIPTOR":
                    _record = (reader.GetAttribute("Name") ?? "", reader.GetAttribute("IsRoot") == "1", reader.GetAttribute("IsEnum") == "1");
                    return;

                case "ERDATACONTAINERDESCRIPTORITEM" when _record is { } record && reader.GetAttribute("Name") is { } field:
                    var type = reader.GetAttribute("Type");
                    _current.Fields.Add(new ModelField(record.Name, field,
                        record.IsEnum ? "EnumValue" : type is null ? null : TypeNames.GetValueOrDefault(type, type),
                        reader.GetAttribute("TypeDescriptor"), record.IsRoot));
                    return;

                case "ERTEXTFORMAT" when depth == _componentDepth + 2:
                    _formatId = Ref(reader.GetAttribute("ID."));
                    return;

                case "ROOT" when _formatId is not null && depth == _componentDepth + 3:
                    _rootDepth = depth;
                    return;

                case "ERFORMATMAPPING" when depth == _componentDepth + 2:
                    _formatMapping = (Ref(reader.GetAttribute("Format")) ?? "", []);
                    _pendingFormatBindings.Add((_current, _formatMapping.Value.FormatId, _formatMapping.Value.Bindings));
                    return;

                case "ERFORMATCOMPONENTPROPERTYBINDING":
                    OnFormatBinding(reader);
                    return;

                case "ERDATACONTAINERPATHBINDING" or "ERDATACONTAINERPATHVALIDATIONBINDING":
                    var expression = reader.GetAttribute("ExpressionAsString") ?? "";
                    _current.Bindings.Add(new BindingItem(name.Equals("ERDataContainerPathBinding", StringComparison.OrdinalIgnoreCase) ? "Model" : "Validation",
                        reader.GetAttribute("Path"), null, null, expression));
                    return;

                case "ERMODELITEMDEFINITION":
                    _sources.Add((depth, reader.GetAttribute("ParentPath"), null, null, null, null));
                    return;

                case "ERMODELITEMVALUEDEFINITION" when _sources.Count > 0 && _sources[^1].Name is null:
                    _sources[^1] = _sources[^1] with { Name = reader.GetAttribute("Name") };
                    return;
            }

            // The handler: the first child of ValueSource.
            if (_sources.Count > 0 && _sources[^1].Kind is null && stack[^1].Equals("ValueSource", StringComparison.OrdinalIgnoreCase))
            {
                _sources[^1] = _sources[^1] with
                {
                    Kind = HandlerKind(name),
                    Target = TargetAttributes.Select(reader.GetAttribute).FirstOrDefault(v => !string.IsNullOrEmpty(v)),
                    Expression = reader.GetAttribute("ExpressionAsString"),
                };
                return;
            }

            if (_rootDepth >= 0 && IsFormatElement(name) && reader.GetAttribute("ID.") is { } id)
            {
                OnFormatElement(reader, name, id, depth);
            }
        }

        private void OnFormatElement(XmlReader reader, string name, string id, int depth)
        {
            var kind = FormatElementKind(name);
            var elementName = reader.GetAttribute("Name")
                ?? reader.GetAttribute("ExcelRange")
                ?? reader.GetAttribute("ExcelSheetName");
            var parentPath = _elementStack.Count > 0 ? _elementStack[^1].Path : "";
            var parentIndex = _elementStack.Count > 0 ? _elementStack[^1].Index : null;
            var path = elementName is null ? parentPath : parentPath.Length == 0 ? elementName : $"{parentPath}/{elementName}";
            var detail = reader.GetAttribute("ExcelRange")
                ?? reader.GetAttribute("ExcelSheetName")
                ?? reader.GetAttribute("Encoding")
                ?? reader.GetAttribute("Value");

            _elementPaths[Ref(id)!] = (path, kind);
            var index = parentIndex;
            if (elementName is not null)
            {
                index = _current!.Elements.Count;
                _current.Elements.Add(new FormatElement(parentIndex, kind, elementName, path, detail));
            }

            if (!reader.IsEmptyElement)
            {
                _elementStack.Add((depth, path, index));
            }
        }

        private void OnFormatBinding(XmlReader reader)
        {
            var expression = reader.GetAttribute("ExpressionAsString") ?? "";
            var property = reader.GetAttribute("PropertyName");
            if (IsConstantEnabled(property, expression))
            {
                return;
            }

            var componentId = Ref(reader.GetAttribute("Component")) ?? "";
            var binding = new BindingItem("Format", null, componentId, property, expression);
            if (_formatMapping is { } mapping)
            {
                mapping.Bindings.Add((binding, componentId));
            }
            else
            {
                _current!.Bindings.Add(binding);
            }
        }

        public void OnEnd(int depth)
        {
            if (depth == _deltaDepth)
            {
                _deltaDepth = -1;
            }

            if (depth == _rootDepth)
            {
                _rootDepth = -1;
            }

            if (_elementStack.Count > 0 && _elementStack[^1].Depth == depth)
            {
                _elementStack.RemoveAt(_elementStack.Count - 1);
            }

            if (_sources.Count > 0 && _sources[^1].Depth == depth)
            {
                var s = _sources[^1];
                _sources.RemoveAt(_sources.Count - 1);
                if (s.Name is not null && _current is not null)
                {
                    var path = string.IsNullOrEmpty(s.ParentPath) ? s.Name : $"{s.ParentPath}/{s.Name}";
                    _current.DataSources.Add(new DataSourceItem(path, s.Kind ?? "Unknown", s.Target, s.Expression));
                }
            }

            if (depth == _componentDepth)
            {
                _current = null;
                _componentDepth = -1;
                _record = null;
            }
        }

        /// <summary>Gives format bindings the path of their element, when the format is in this file.</summary>
        public List<ComponentContent> Finish()
        {
            foreach (var (component, _, bindings) in _pendingFormatBindings)
            {
                foreach (var (binding, componentId) in bindings)
                {
                    component.Bindings.Add(_elementPaths.TryGetValue(componentId, out var element)
                        ? binding with { Target = element.Path.Length > 0 ? element.Path : element.Kind }
                        : binding);
                }
            }

            return _components;
        }
    }

    /// <summary>
    /// A format element under Root: ERTextFormat… elements, and ERExcelPictureComponent
    /// (an image in an Excel or Word template), the only other kind in the Microsoft package.
    /// </summary>
    internal static bool IsFormatElement(string name) => name.StartsWith("ER", StringComparison.OrdinalIgnoreCase);

    /// <summary>ERTextFormatXMLElement → XMLElement; ERExcelPictureComponent → ExcelPictureComponent.</summary>
    internal static string FormatElementKind(string name) =>
        name.StartsWith("ERTextFormat", StringComparison.OrdinalIgnoreCase) ? name["ERTextFormat".Length..] : name[2..];

    /// <summary>A data source handler element name without "ER" and "DataSourceHandler": Table, Class, ...</summary>
    internal static string HandlerKind(string handler)
    {
        var kind = handler.StartsWith("ER", StringComparison.OrdinalIgnoreCase) ? handler[2..] : handler;
        foreach (var suffix in new[] { "DataSourceHandler", "DatasourceHandler", "Datasource", "DataSource" })
        {
            if (kind.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && kind.Length > suffix.Length)
            {
                return kind[..^suffix.Length];
            }
        }

        return kind;
    }

    /// <summary>"{guid},N" or "{guid}" → "{GUID}".</summary>
    private static string? Ref(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        var comma = value.IndexOf(',');
        return (comma >= 0 ? value[..comma] : value).Trim().ToUpperInvariant();
    }
}
