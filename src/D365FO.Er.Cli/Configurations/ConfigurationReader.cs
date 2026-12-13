using System.Xml;

namespace D365FO.Er.Cli.Configurations;

/// <summary>A configuration file could not be read. <see cref="Code"/> goes into the envelope.</summary>
public sealed class ConfigurationReadException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Reads the summary of one exported ER configuration file: the configuration, its
/// version and its components. See docs/er-xml/README.md for the file layout.
/// The file is streamed, because exports can be larger than 30 MB.
/// </summary>
public static class ConfigurationReader
{
    // ERSolutionVersion/@VersionStatus, engine enum SolutionVersionStatus.
    private static readonly string[] StatusNames = ["Draft", "Completed", "Shared", "Discontinued"];

    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreWhitespace = true,
        IgnoreProcessingInstructions = true,
    };

    public static ConfigurationInfo Read(string path)
    {
        if (!File.Exists(path))
        {
            throw new ConfigurationReadException("FILE_NOT_FOUND", $"File '{path}' does not exist.");
        }

        try
        {
            using var reader = XmlReader.Create(path, Settings);
            return Read(reader, Path.GetFileName(path));
        }
        catch (XmlException ex)
        {
            throw new ConfigurationReadException("INVALID_XML", $"File '{path}' is not valid XML: {ex.Message}");
        }
    }

    private static ConfigurationInfo Read(XmlReader reader, string fileName)
    {
        var state = new ReadState();
        var path = new List<string>();

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                var name = reader.LocalName;
                var depth = path.Count;

                if (depth == 0 && name != "ERSolutionVersion")
                {
                    throw new ConfigurationReadException("NOT_ER_CONFIGURATION",
                        $"The root element is '{name}', not 'ERSolutionVersion'. This is not an exported ER configuration.");
                }

                state.OnElement(reader, path, name);

                if (reader.IsEmptyElement)
                {
                    state.OnEnd(path, name, depth);
                }
                else
                {
                    path.Add(name);
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement)
            {
                var name = path[^1];
                path.RemoveAt(path.Count - 1);
                state.OnEnd(path, name, path.Count);
            }
        }

        return state.Build(fileName);
    }

    private static int? Int(string? value) => int.TryParse(value, out var n) ? n : null;

    private static string ComponentKind(string versionElement) => versionElement.ToUpperInvariant() switch
    {
        "ERDATAMODELVERSION" => "DataModel",
        "ERMODELMAPPINGVERSION" => "ModelMapping",
        "ERFORMATVERSION" => "Format",
        "ERFORMATMAPPINGVERSION" => "FormatMapping",
        _ => versionElement.EndsWith("Version", StringComparison.Ordinal)
            ? versionElement[..^"Version".Length]
            : versionElement,
    };

    /// <summary>Collects what the reader sees, element by element.</summary>
    private sealed class ReadState
    {
        private string? _versionNumber;
        private string? _publicVersion;
        private string? _status;
        private Dictionary<string, string>? _solution;
        private string? _vendor;
        private readonly List<ComponentBuilder> _components = [];
        private ComponentBuilder? _current;

        // The file component (text/XML/JSON or Excel/Word) being read inside a format.
        private FileContext? _file;

        public void OnElement(XmlReader reader, List<string> path, string name)
        {
            var depth = path.Count;

            if (depth == 0)
            {
                _versionNumber = reader.GetAttribute("Number");
                _publicVersion = reader.GetAttribute("PublicVersionNumber");
                var status = Int(reader.GetAttribute("VersionStatus"));
                _status = status is >= 0 and < 4 ? StatusNames[status.Value] : status?.ToString();
                return;
            }

            if (depth == 2 && path[1] == "Solution" && name == "ERSolution")
            {
                _solution = Attributes(reader);
                return;
            }

            if (name == "ERVendor" && _vendor is null && path.Count >= 2 && path[1] == "Solution")
            {
                _vendor = reader.GetAttribute("Name");
                return;
            }

            if (depth < 2 || path[1] != "Contents.")
            {
                return;
            }

            // Root Contents./<component version>
            if (depth == 2)
            {
                _current = new ComponentBuilder(ComponentKind(name), reader.GetAttribute("ID."), reader.GetAttribute("Number"));
                _components.Add(_current);
                return;
            }

            if (_current is null)
            {
                return;
            }

            if (depth == 3 && name == "Delta")
            {
                _current.HasDelta = true;
                return;
            }

            // Everything under Delta describes changes, not the component itself.
            if (path.Count > 3 && path[3] == "Delta")
            {
                return;
            }

            // <component version>/<Model|Mapping|Format>/<inner element>
            if (depth == 4 && _current.Inner is null)
            {
                _current.Inner = Attributes(reader);
                return;
            }

            if (_current.Kind == "DataModel" && name == "ERDataContainerDescriptor" && reader.GetAttribute("IsRoot") == "1")
            {
                _current.Roots.Add(reader.GetAttribute("Name") ?? "");
                return;
            }

            if (_current.Kind == "Format")
            {
                OnFormatElement(reader, name, depth);
            }
        }

        private void OnFormatElement(XmlReader reader, string name, int depth)
        {
            switch (name)
            {
                case "ERTextFormatFileComponent":
                    _file = new FileContext(depth, isExcel: false);
                    break;
                case "ERTextFormatExcelFileComponent":
                    _file = new FileContext(depth, isExcel: true);
                    break;
                case "ERTextFormatPDFFileComponent":
                    _current!.FileTypes.Add("PDF");
                    break;
                case "ERTextFormatExcelTemplate" when _file is { IsExcel: true }:
                    var fileName = reader.GetAttribute("Filename") ?? "";
                    if (fileName.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
                    {
                        _file.IsWord = true;
                    }

                    break;
                default:
                    if (_file is { IsExcel: false })
                    {
                        if (name.StartsWith("ERTextFormatXML", StringComparison.OrdinalIgnoreCase))
                        {
                            _file.HasXml = true;
                        }
                        else if (name.StartsWith("ERTextFormatJSON", StringComparison.OrdinalIgnoreCase))
                        {
                            _file.HasJson = true;
                        }
                    }
                    else if (_file is null)
                    {
                        // Some formats (mostly import formats) put their elements directly
                        // under Root, without a file component. Infer the file type from them.
                        if (name.StartsWith("ERTextFormatXML", StringComparison.OrdinalIgnoreCase))
                        {
                            _current!.RootTypes.Add("XML");
                        }
                        else if (name.StartsWith("ERTextFormatJSON", StringComparison.OrdinalIgnoreCase))
                        {
                            _current!.RootTypes.Add("JSON");
                        }
                        else if (name is "ERTextFormatSequence" or "ERTextFormatString")
                        {
                            _current!.RootTypes.Add("Text");
                        }
                    }

                    break;
            }
        }

        public void OnEnd(List<string> path, string name, int depth)
        {
            if (_file is not null && depth == _file.Depth
                && (name == "ERTextFormatFileComponent" || name == "ERTextFormatExcelFileComponent"))
            {
                _current!.FileTypes.Add(_file.Output);
                _file = null;
            }

            if (depth == 2 && path.Count >= 2 && path[1] == "Contents.")
            {
                _current = null;
            }
        }

        public ConfigurationInfo Build(string fileName)
        {
            if (_solution is null || !_solution.TryGetValue("ID.", out var id))
            {
                throw new ConfigurationReadException("NOT_ER_CONFIGURATION",
                    "The file has no Solution/ERSolution element with an ID. This is not an exported ER configuration.");
            }

            var components = _components.Select(c => c.Build()).ToList();

            var configuration = new ConfigurationSummary(
                Id: VersionRef.Parse(id)!.Id,
                Name: _solution.GetValueOrDefault("Name") ?? "",
                Description: _solution.GetValueOrDefault("Description"),
                Kind: ConfigurationKind(components),
                Version: Int(_versionNumber),
                PublicVersion: _publicVersion,
                Status: _status,
                Vendor: _vendor,
                CountryRegionCodes: (_solution.GetValueOrDefault("CountryRegionCodes") ?? "")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                Parent: VersionRef.Parse(_solution.GetValueOrDefault("Base")));

            return new ConfigurationInfo(fileName, configuration, components);
        }

        // A configuration's kind is its "top" component: a format configuration also
        // holds a format mapping, and so on.
        private static string ConfigurationKind(List<ComponentSummary> components)
        {
            foreach (var kind in new[] { "Format", "ModelMapping", "DataModel" })
            {
                if (components.Any(c => c.Kind == kind))
                {
                    return kind;
                }
            }

            return components.FirstOrDefault()?.Kind ?? "Unknown";
        }

        private static Dictionary<string, string> Attributes(XmlReader reader)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (reader.MoveToFirstAttribute())
            {
                do
                {
                    result[reader.LocalName] = reader.Value;
                }
                while (reader.MoveToNextAttribute());

                reader.MoveToElement();
            }

            return result;
        }
    }

    private sealed class FileContext(int depth, bool isExcel)
    {
        public int Depth { get; } = depth;
        public bool IsExcel { get; } = isExcel;
        public bool IsWord { get; set; }
        public bool HasXml { get; set; }
        public bool HasJson { get; set; }

        public string Output => IsExcel
            ? (IsWord ? "Word" : "Excel")
            : HasXml ? "XML" : HasJson ? "JSON" : "Text";
    }

    private sealed class ComponentBuilder(string kind, string? id, string? number)
    {
        public string Kind { get; } = kind;
        public bool HasDelta { get; set; }
        public Dictionary<string, string>? Inner { get; set; }
        public List<string> Roots { get; } = [];
        public List<string> FileTypes { get; } = [];

        // File types inferred from elements outside any file component.
        public List<string> RootTypes { get; } = [];

        // Strings also sit inside XML and JSON elements, so XML or JSON wins over Text.
        private List<string> RootFileType()
        {
            foreach (var type in new[] { "XML", "JSON", "Text" })
            {
                if (RootTypes.Contains(type))
                {
                    return [type];
                }
            }

            return [];
        }

        public ComponentSummary Build()
        {
            var versionRef = VersionRef.Parse(id);
            var inner = Inner ?? [];
            var summary = new ComponentSummary(
                Kind,
                versionRef?.Id ?? "",
                Int(number) ?? versionRef?.Version,
                inner.GetValueOrDefault("Name"),
                VersionRef.Parse(inner.GetValueOrDefault("Base")),
                HasDelta);

            return Kind switch
            {
                "DataModel" => summary with { Roots = Roots },
                "ModelMapping" => summary with
                {
                    Model = VersionRef.Parse(inner.GetValueOrDefault("ModelVersion") ?? inner.GetValueOrDefault("Model")) is { } m
                        ? new ModelLink(m.Id, m.Version, inner.GetValueOrDefault("ModelName"), inner.GetValueOrDefault("DataContainerDescriptor"))
                        : null,
                    Direction = inner.GetValueOrDefault("Direction") == "1" ? "ToDestination" : "ToModel",
                },
                "FormatMapping" => summary with
                {
                    Format = VersionRef.Parse(inner.GetValueOrDefault("FormatVersion") ?? inner.GetValueOrDefault("Format")),
                },
                "Format" => summary with
                {
                    FileTypes = FileTypes.Count > 0 ? FileTypes.Distinct().ToList() : RootFileType(),
                    Import = inner.GetValueOrDefault("DataImportSupport") == "1",
                },
                _ => summary,
            };
        }
    }
}
