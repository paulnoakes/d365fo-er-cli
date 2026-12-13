using System.Text.RegularExpressions;
using System.Xml.Linq;
using D365FO.Er.Cli.Configurations;
using D365FO.Er.Cli.Index;
using static D365FO.Er.Cli.Configurations.Decompiler;

namespace D365FO.Er.Cli.Validation;

/// <summary>One problem that validate found.</summary>
/// <param name="Severity">error: ER will not accept or run it; warning: it may fail; info: not checked, or a note.</param>
/// <param name="Component">The component name (or kind) it is in; null for the configuration.</param>
/// <param name="Path">The data source, binding, element or model path it is about.</param>
public sealed record Issue(string Severity, string Code, string? Component, string? Path, string Message);

/// <summary>Options for <see cref="Validator.Validate"/>.</summary>
/// <param name="Index">The configuration index, for references to other files; null to skip those checks.</param>
/// <param name="Aot">Looks up AOT names through d365fo; null to skip those checks.</param>
public sealed record ValidateOptions(ConfigurationIndex? Index, AotLookup? Aot, int MaxIssues = 500);

/// <summary>
/// Checks one exported ER configuration: references to other configurations and their
/// versions, bindings against the data model and the format, the data source names that
/// formulas use, and the AOT names (tables, classes, enums, EDTs) that data sources use.
/// </summary>
public static partial class Validator
{
    public static object Validate(string path, ValidateOptions options)
    {
        var info = ConfigurationReader.Read(path);
        var root = LoadLight(path);
        var versions = Child(root, "Contents.")?.Elements().ToList() ?? [];
        var issues = new List<Issue>();
        var checks = new Dictionary<string, string>();
        var aotNames = new List<(string Kind, string Name, string Component, string Path)>();

        // Components of this file, by ID: a mapping's model or format is often in the same file.
        var here = new Dictionary<string, (ComponentSummary Summary, XElement? Inner)>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < Math.Min(versions.Count, info.Components.Count); i++)
        {
            here.TryAdd(info.Components[i].Id, (info.Components[i], Inner(versions[i])));
        }

        var references = new References(options.Index, here, issues);
        checks["references"] = options.Index is null
            ? "skipped: no index. Run 'd365fo-er index add <folder>' to check references to other files."
            : "index";

        // 1. The parent configuration.
        if (info.Configuration.Parent is { } parent)
        {
            references.Configuration(parent);
        }

        for (var i = 0; i < Math.Min(versions.Count, info.Components.Count); i++)
        {
            var summary = info.Components[i];
            var inner = Inner(versions[i]);
            var component = summary.Name ?? summary.Kind;

            // 2. The component that a derived component is made from.
            if (summary.DerivedFrom is { } from)
            {
                references.Component(from, summary.Kind, component, "derived from");
            }

            if (inner is null)
            {
                continue;
            }

            switch (summary.Kind)
            {
                case "ModelMapping":
                    var sources = DataSources(inner, component, issues, aotNames);
                    if (summary.Model is { } model)
                    {
                        var fields = references.Model(new VersionRef(model.Id, model.Version), component, out var roots);
                        if (fields is not null && summary.Direction != "ToDestination")
                        {
                            ModelBindings(inner, fields, roots, model.Root, component, issues);
                        }
                    }

                    Formulas(inner, sources, component, issues);
                    foreach (var d in Descendants(inner, "ERTableDestination"))
                    {
                        if (Attr(d, "Table") is { Length: > 0 } table)
                        {
                            aotNames.Add(("table", table, component, $"destination {Attr(d, "Name")}"));
                        }
                    }

                    break;

                case "FormatMapping":
                    var formatSources = DataSources(inner, component, issues, aotNames);
                    if (summary.Format is { } format && references.Format(format, component) is { } elements)
                    {
                        FormatBindings(inner, elements, component, issues);
                    }

                    Formulas(inner, formatSources, component, issues);
                    break;
            }
        }

        // 3. AOT names, in one set of d365fo calls.
        if (aotNames.Count == 0)
        {
            checks["aot"] = "nothing to check: no data source uses a table, class, enum or EDT";
        }
        else if (options.Aot is null)
        {
            checks["aot"] = "skipped: d365fo is not on PATH, or --aot off was given";
            issues.Add(new Issue("info", "AOT_NOT_CHECKED", null, null,
                $"{aotNames.Select(n => (n.Kind, n.Name)).Distinct().Count()} AOT names were not checked. Install d365fo-cli and build its index ('d365fo index refresh') to check them."));
        }
        else
        {
            checks["aot"] = "d365fo";
            var answers = options.Aot.Check(aotNames.Select(n => (n.Kind, n.Name)));
            foreach (var (kind, name, component, where) in aotNames)
            {
                var answer = answers[(kind, name)];
                if (answer.Status == "notFound")
                {
                    issues.Add(new Issue("warning", "AOT_NAME_NOT_FOUND", component, where,
                        $"The {Describe(kind)} '{name}' is not in the d365fo index. Check the name, or the models that d365fo indexes."));
                }
                else if (answer.Status == "unknown")
                {
                    issues.Add(new Issue("info", "AOT_NAME_NOT_CHECKED", component, where,
                        $"d365fo could not confirm the {Describe(kind)} '{name}'."));
                }
            }
        }

        var counts = new
        {
            errors = issues.Count(i => i.Severity == "error"),
            warnings = issues.Count(i => i.Severity == "warning"),
            infos = issues.Count(i => i.Severity == "info"),
        };

        var ordered = issues
            .OrderBy(i => i.Severity switch { "error" => 0, "warning" => 1, _ => 2 })
            .ToList();

        return new
        {
            file = Path.GetFullPath(path),
            configuration = new { info.Configuration.Name, info.Configuration.Version, info.Configuration.Kind },
            valid = counts.errors == 0,
            counts,
            checks,
            issues = ordered.Take(options.MaxIssues).ToList(),
            limits = ordered.Count > options.MaxIssues
                ? new { omittedIssues = ordered.Count - options.MaxIssues, hint = "Use --max-issues to see more." }
                : null,
        };
    }

    private static string Describe(string kind) => kind switch
    {
        "edt" => "EDT",
        _ => kind,
    };

    // ------------------------------------------------------------------ references

    /// <summary>Finds referenced configurations and components in this file or in the index.</summary>
    private sealed class References(
        ConfigurationIndex? index,
        Dictionary<string, (ComponentSummary Summary, XElement? Inner)> here,
        List<Issue> issues)
    {
        private readonly Dictionary<string, List<ComponentContent>> _contents = new(StringComparer.OrdinalIgnoreCase);

        public void Configuration(VersionRef parent)
        {
            if (index is null)
            {
                return;
            }

            var versions = index.ConfigurationVersions(parent.Id);
            if (versions.Count == 0)
            {
                issues.Add(new Issue("warning", "REFERENCE_NOT_INDEXED", null, null,
                    $"The parent configuration {parent.Id} is not in the index. Add the folder with its files: 'd365fo-er index add <folder>'."));
            }
            else if (parent.Version is { } v && !versions.Contains(v))
            {
                issues.Add(new Issue("warning", "VERSION_NOT_INDEXED", null, null,
                    $"Version {v} of the parent configuration {parent.Id} is not in the index. Indexed versions: {string.Join(", ", versions)}."));
            }
        }

        /// <summary>Checks a referenced component; returns the file ("" for this file) and its summary.</summary>
        public (string File, ComponentSummary Summary)? Component(VersionRef reference, string kind, string component, string what, bool quiet = false)
        {
            if (here.TryGetValue(reference.Id, out var local) && local.Summary.Kind == kind
                && (reference.Version is null || local.Summary.Version == reference.Version))
            {
                return ("", local.Summary);
            }

            if (index is null)
            {
                return null;
            }

            var found = index.ComponentFile(reference.Id, reference.Version, kind);
            if (found is null)
            {
                if (quiet)
                {
                    return null;
                }

                issues.Add(new Issue("warning", "REFERENCE_NOT_INDEXED", component, null,
                    $"The {Kind(kind)} that this component is {what} ({reference.Id}) is not in the index. Add the folder with its file: 'd365fo-er index add <folder>'."));
                return null;
            }

            if (!quiet && reference.Version is { } v && found.Value.Version != v)
            {
                issues.Add(new Issue("warning", "VERSION_NOT_INDEXED", component, null,
                    $"Version {v} of the {Kind(kind)} that this component is {what} ('{found.Value.ConfigurationName}') is not in the index. The newest indexed version, {found.Value.Version}, is used for the other checks."));
            }

            var summary = ConfigurationReader.Read(found.Value.File).Components
                .FirstOrDefault(c => c.Id.Equals(reference.Id, StringComparison.OrdinalIgnoreCase) && c.Kind == kind);
            return summary is null ? null : (found.Value.File, summary);
        }

        /// <summary>The records of the data model that a model mapping uses, or null if it cannot be found.</summary>
        public Dictionary<string, Dictionary<string, ModelField>>? Model(VersionRef model, string component, out List<string> roots)
        {
            roots = [];
            var fields = ModelFields(model, component, quiet: false);
            if (fields is null)
            {
                return null;
            }

            // The model version of a mapping is the one it was made for, but ER also runs it with
            // later model versions, and Microsoft's mappings bind fields added in them.
            if (model.Version is not null && ModelFields(model with { Version = null }, component, quiet: true) is { } newest)
            {
                fields = [.. fields, .. newest];
            }

            roots = fields.Where(f => f.RecordIsRoot).Select(f => f.Record).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return fields
                .GroupBy(f => f.Record, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(f => f.Key, f => f.First(), StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The fields of a data model. A derived model also gets the fields of its base
        /// model: ER makes it from the base version and its delta, and a field added to the
        /// base after the derived version was made is not in the derived file.
        /// </summary>
        private List<ModelField>? ModelFields(VersionRef model, string component, bool quiet, int depth = 0)
        {
            var found = Component(model, "DataModel", component, "mapped to", quiet);
            if (found is null)
            {
                return null;
            }

            var fields = found.Value.File.Length == 0 && here.TryGetValue(model.Id, out var local) && local.Inner is { } inner
                ? Validator.ModelFields(inner)
                : Content(found.Value.File, found.Value.Summary);
            if (fields is not null && depth < 10 && found.Value.Summary.DerivedFrom is { } from
                && ModelFields(from, component, quiet: true, depth + 1) is { } baseFields)
            {
                fields = [.. fields, .. baseFields];
            }

            return fields;
        }

        /// <summary>The IDs of all elements of the format that a format mapping binds, or null.</summary>
        public HashSet<string>? Format(VersionRef format, string component)
        {
            var found = Component(format, "Format", component, "binding");
            if (found is null)
            {
                return null;
            }

            XElement? inner;
            if (found.Value.File.Length == 0)
            {
                inner = here[format.Id].Inner;
            }
            else
            {
                var other = LoadLight(found.Value.File);
                var info = ConfigurationReader.Read(found.Value.File);
                var versions = Child(other, "Contents.")?.Elements().ToList() ?? [];
                var i = info.Components.ToList().FindIndex(c => c.Id.Equals(format.Id, StringComparison.OrdinalIgnoreCase) && c.Kind == "Format");
                inner = i >= 0 && i < versions.Count ? Inner(versions[i]) : null;
            }

            var formatRoot = Child(inner, "Root");
            return formatRoot is null
                ? null
                : formatRoot.Descendants().Select(e => Ref(Attr(e, "ID."))).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        private List<ModelField>? Content(string file, ComponentSummary summary)
        {
            if (!_contents.TryGetValue(file, out var contents))
            {
                contents = ContentReader.Read(file);
                _contents[file] = contents;
            }

            var i = ConfigurationReader.Read(file).Components.ToList().FindIndex(c => c.Id == summary.Id && c.Kind == summary.Kind);
            return i >= 0 && i < contents.Count ? contents[i].Fields : null;
        }

        private static string Kind(string kind) => kind switch
        {
            "DataModel" => "data model",
            "ModelMapping" => "model mapping",
            "FormatMapping" => "format mapping",
            _ => "format",
        };
    }

    private static List<ModelField> ModelFields(XElement model) =>
        Descendants(model, "ERDataContainerDescriptor")
            .SelectMany(d => Descendants(d, "ERDataContainerDescriptorItem").Select(f => new ModelField(
                Attr(d, "Name") ?? "", Attr(f, "Name") ?? "", ContentReader.TypeName(Attr(f, "Type")), Attr(f, "TypeDescriptor"), Attr(d, "IsRoot") == "1")))
            .ToList();

    // ------------------------------------------------------------------ data sources

    /// <summary>A data source: its path, and the parameters its formula can use.</summary>
    private sealed record Source(string Path, string Name, string? Parent, HashSet<string> Parameters, string? Formula);

    private static readonly Dictionary<string, (string Kind, string[] Attributes)> AotHandlers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Table"] = ("table", ["Table"]),
        ["RetailTable"] = ("table", ["Table"]),
        ["Class"] = ("class", ["ClassName"]),
        ["Object"] = ("class", ["ClassName"]),
        ["Enum"] = ("enum", ["EnumName"]),
        ["EnumParameter"] = ("enum", ["EnumName"]),
        ["UserParameter"] = ("edt", ["ExtendedDataTypeName", "EnumName"]),
    };

    private static List<Source> DataSources(XElement mapping, string component, List<Issue> issues,
        List<(string Kind, string Name, string Component, string Path)> aotNames)
    {
        var definition = Child(mapping, "Datasource")?.Elements().FirstOrDefault();
        var items = Child(definition, "Contents.")?.Elements().Where(e => Is(e, "ERModelItemDefinition")).ToList() ?? [];
        var sources = new List<Source>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var value = Child(item, "ValueDefinition")?.Elements().FirstOrDefault();
            var handler = Child(value, "ValueSource")?.Elements().FirstOrDefault();
            var name = Attr(value, "Name") ?? "";
            var parent = Attr(item, "ParentPath");
            // A '/' in a name is written '\/' in a path.
            var path = string.IsNullOrEmpty(parent) ? name : $"{parent}/{name.Replace("/", @"\/")}";
            if (!paths.Add(path))
            {
                // Microsoft's own configurations have some (257), so ER accepts them.
                issues.Add(new Issue("warning", "DUPLICATE_DATA_SOURCE", component, path,
                    $"Two data sources have the path '{path}'. Give them different names."));
            }

            var parameters = handler is null
                ? []
                : Descendants(handler, "ERParameterDescriptor").Select(p => Attr(p, "Name")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            sources.Add(new Source(path, name, string.IsNullOrEmpty(parent) ? null : parent, parameters, Attr(handler, "ExpressionAsString")));

            if (handler is not null && AotHandlers.TryGetValue(ContentReader.HandlerKind(handler.Name.LocalName), out var aot)
                && aot.Attributes.Select(a => Attr(handler, a)).FirstOrDefault(v => !string.IsNullOrEmpty(v)) is { } target)
            {
                // A user parameter can use an enum (EnumName) in place of an EDT.
                var kind = aot.Kind == "edt" && string.IsNullOrEmpty(Attr(handler, "ExtendedDataTypeName")) ? "enum" : aot.Kind;
                aotNames.Add((kind, target, component, path));
            }
        }

        // A parent path can name a field of another data source: only its first name must be a data source.
        var roots = sources.Where(s => s.Parent is null).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var s in sources.Where(s => s.Parent is not null))
        {
            var head = SplitPath(s.Parent!)[0];
            if (!roots.Contains(head))
            {
                issues.Add(new Issue("error", "DATA_SOURCE_PARENT_MISSING", component, s.Path,
                    $"The data source '{s.Name}' is under '{head}', but no data source has that name."));
            }
        }

        return sources;
    }

    // ------------------------------------------------------------------ bindings

    private static void ModelBindings(XElement mapping, Dictionary<string, Dictionary<string, ModelField>> records,
        List<string> roots, string? rootRecord, string component, List<Issue> issues)
    {
        // A mapping with no root name uses the model's only root record.
        var root = string.IsNullOrEmpty(rootRecord) ? (roots.Count == 1 ? roots[0] : null) : rootRecord;
        if (root is null)
        {
            issues.Add(new Issue("info", "MODEL_ROOT_NOT_SET", component, null,
                "The mapping names no root record and the data model has more than one, so the bindings were not checked against the model."));
            return;
        }

        if (!records.ContainsKey(root))
        {
            issues.Add(new Issue("error", "MODEL_ROOT_NOT_FOUND", component, root,
                $"The data model has no record '{root}', the root record that the mapping uses."));
            return;
        }

        foreach (var binding in Descendants(mapping, "ERDataContainerPathBinding"))
        {
            var path = Attr(binding, "Path");
            if (string.IsNullOrEmpty(path))
            {
                continue;
            }

            var record = root;
            var names = SplitPath(path);
            for (var i = 0; i < names.Count; i++)
            {
                if (record is null || !records.TryGetValue(record, out var fields) || !fields.TryGetValue(names[i], out var field))
                {
                    issues.Add(new Issue("error", "MODEL_PATH_NOT_FOUND", component, path,
                        $"The binding's model path has no field '{names[i]}'" + (record is null ? "." : $" in the record '{record}'.")));
                    break;
                }

                record = field.TypeDescriptor;
            }
        }
    }

    private static void FormatBindings(XElement mapping, HashSet<string> elements, string component, List<Issue> issues)
    {
        foreach (var binding in Descendants(mapping, "ERFormatComponentPropertyBinding"))
        {
            var target = Ref(Attr(binding, "Component"));
            if (target is not null && !elements.Contains(target))
            {
                issues.Add(new Issue("error", "BINDING_TARGET_MISSING", component, target,
                    $"A binding of the property '{Attr(binding, "PropertyName") ?? "Value"}' names the format element {target}, which is not in the format."));
            }
        }
    }

    /// <summary>"a\/b/c" → ["a/b", "c"]: '/' joins names; '\/' is a '/' in a name.</summary>
    internal static List<string> SplitPath(string path) =>
        SlashPattern().Split(path).Select(p => p.Replace(@"\/", "/")).ToList();

    [GeneratedRegex(@"(?<!\\)/")]
    private static partial Regex SlashPattern();

    // ------------------------------------------------------------------ formulas

    // Names that a formula can use and that are not data sources.
    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase) { "true", "false", "null", "@" };

    private static void Formulas(XElement mapping, List<Source> sources, string component, List<Issue> issues)
    {
        var roots = sources.Where(s => s.Parent is null).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // A calculated field can also use the data sources next to it (Microsoft's files do).
        var children = sources.Where(s => s.Parent is not null)
            .GroupBy(s => s.Parent!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        HashSet<string> none = [];
        foreach (var s in sources.Where(s => !string.IsNullOrEmpty(s.Formula)))
        {
            Check(s.Formula!, s.Parameters, s.Parent is not null && children.TryGetValue(s.Parent, out var near) ? near : none, s.Path);
        }

        foreach (var b in Descendants(mapping, "ERDataContainerPathBinding").Concat(Descendants(mapping, "ERFormatComponentPropertyBinding")))
        {
            // A validation binding's formula is a caption ("Mapping validations"); its rules are checked below.
            if (Child(b, "ValidationRules") is null && Attr(b, "ExpressionAsString") is { Length: > 0 } formula)
            {
                Check(formula, none, none, Attr(b, "Path") ?? Ref(Attr(b, "Component")));
            }
        }

        // The formulas of validation rules.
        foreach (var rule in Descendants(mapping, "ValidationRules").SelectMany(r => r.Elements()))
        {
            foreach (var formula in new[] { rule.Attribute("condition")?.Value, rule.Attribute("message")?.Value })
            {
                if (!string.IsNullOrEmpty(formula))
                {
                    Check(formula, none, none, Attr(rule.Parent?.Parent, "Path") ?? Ref(Attr(rule.Parent?.Parent, "Component")));
                }
            }
        }

        void Check(string formula, HashSet<string> parameters, HashSet<string> siblings, string? where)
        {
            foreach (var name in Names(formula).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var head = SplitPath(name)[0];
                if (!roots.Contains(name) && !roots.Contains(head) && !parameters.Contains(name)
                    && !siblings.Contains(name) && !Keywords.Contains(name))
                {
                    issues.Add(new Issue("warning", "FORMULA_NAME_NOT_FOUND", component, where,
                        $"The formula uses '{name}', which is not a data source{(parameters.Count > 0 ? " or a parameter" : "")}: {Short(formula)}"));
                }
            }
        }
    }

    private static string Short(string formula)
    {
        var flat = WhitespacePattern().Replace(formula, " ").Trim();
        return flat.Length <= 120 ? flat : flat[..117] + "...";
    }

    /// <summary>
    /// The first names of the paths in a formula: 'model' in model.Lines.Amount. Text,
    /// labels, functions (a name before '('), and names after '.' are left out. A quoted
    /// name can be a name with '/' ('Country/region entity') or a path ('#Common/$Rate').
    /// </summary>
    public static IEnumerable<string> Names(string formula)
    {
        var code = TextPattern().Replace(formula, " 0 ");
        var tokens = TokenPattern().Matches(code).Select(m => m.Value).ToList();
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (!(char.IsLetter(t[0]) || t[0] is '_' or '$' or '#' or '\'' or '@'))
            {
                continue;
            }

            var previous = i > 0 ? tokens[i - 1] : "";
            var next = i + 1 < tokens.Count ? tokens[i + 1] : "";

            // .Name, .<Relations, .>Relations, .23-EnumValue, Name(
            if (previous == "." || (previous is "<" or ">" && i > 1 && tokens[i - 2] == ".")
                || (previous == "-" && i > 2 && char.IsDigit(tokens[i - 2][0]) && tokens[i - 3] == ".")
                || next == "(")
            {
                continue;
            }

            if (t == "'")
            {
                continue;   // a quote with no end: not a name
            }

            yield return t[0] == '\'' ? t[1..^1].Replace("''", "'") : t;
        }
    }

    // "text" ("" inside), with an optional @ for a label: @"GER_LABEL:Id".
    [GeneratedRegex("@?\"(?:[^\"]|\"\")*\"")]
    private static partial Regex TextPattern();

    // 'quoted name', a name, a number, or one other character.
    [GeneratedRegex(@"'(?:[^']|'')*'|[A-Za-z_$#@][\w$#]*|\d[\w.]*|\S")]
    private static partial Regex TokenPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespacePattern();
}
