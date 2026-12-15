using System.Text.Json;
using D365FO.Er.Cli.Formulas;

namespace D365FO.Er.Cli.Scaffolding;

/// <summary>The kinds of data source that a mapping spec can declare.</summary>
public enum DataSourceKind
{
    Container,
    Object,
    Class,
    /// <summary>An application table as ER's "Table" data source: its static methods ('find()').</summary>
    Table,

    /// <summary>An application table as ER's "Table records" data source: a list of its records.</summary>
    TableRecords,
    Enum,
    Formula,
    GroupBy,
}

/// <summary>An aggregation of a group-by data source. Function is sum, min, max or count.</summary>
public sealed record AggregationSpec(string Name, string Function, string Field);

/// <summary>
/// A data source of a mapping spec. Value is the AOT name (object, class, table, enum), the
/// formula (formula) or the list path (groupBy). Parent is the path of the data source or
/// record that holds it, as ER writes it in ParentPath.
/// </summary>
public sealed record DataSourceSpec(
    string Name,
    string? Parent,
    DataSourceKind Kind,
    string? Value,
    bool Rdp = false,
    bool CrossCompany = false,
    bool AskForQuery = false,
    IReadOnlyList<string>? GroupFields = null,
    IReadOnlyList<AggregationSpec>? Aggregations = null)
{
    /// <summary>The data source's own path: its parent's path, then its name ('/' in the name written as '\/').</summary>
    public string Path => Parent is null ? Escape(Name) : Parent + "/" + Escape(Name);

    public static string Escape(string name) => name.Replace("/", "\\/");
}

/// <summary>
/// The data sources and bindings of a new model mapping, read from a JSON file:
/// <code>
/// { "datasources": [
///     { "name": "ReportDataProvider", "object": "SalesConfirmDP", "rdp": true },
///     { "name": "Enums", "container": true },
///     { "name": "NoYes", "parent": "Enums", "enum": "NoYes" },
///     { "name": "CompanyInfo", "table": "CompanyInfo" },
///     { "name": "Customers", "tableRecords": "CustTable", "crossCompany": true },
///     { "name": "$Header", "formula": "FIRSTORNULL(ReportDataProvider.getSalesConfirmHeaderTmp)" },
///     { "name": "$ByItem", "groupBy": "$Lines", "fields": [ "ItemId" ],
///       "aggregations": [ { "name": "Amount", "function": "sum", "field": "LineAmount" } ] } ],
///   "bindings": { "Document/SalesId": "'$Header'.SalesId" },
///   "types": { "ReportDataProvider/getSalesConfirmHeaderTmp": "list" } }
/// </code>
/// "types" gives the types of paths that d365fo cannot give (or all of them, without d365fo).
/// </summary>
public sealed record MappingSpec(
    IReadOnlyList<DataSourceSpec> DataSources,
    IReadOnlyList<KeyValuePair<string, string>> Bindings,
    IReadOnlyDictionary<string, ErType> Types)
{
    /// <summary>Aggregation functions → ERModelGroupByAggregation SelectionField codes.</summary>
    public static readonly IReadOnlyDictionary<string, int> AggregationCodes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["sum"] = 1, ["min"] = 2, ["max"] = 3, ["count"] = 4,
    };

    private static readonly (string Key, DataSourceKind Kind)[] KindKeys =
    [
        ("container", DataSourceKind.Container), ("object", DataSourceKind.Object), ("class", DataSourceKind.Class),
        ("table", DataSourceKind.Table), ("tableRecords", DataSourceKind.TableRecords), ("enum", DataSourceKind.Enum), ("formula", DataSourceKind.Formula),
        ("groupBy", DataSourceKind.GroupBy),
    ];

    public static MappingSpec Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new ScaffoldException("FILE_NOT_FOUND", $"The spec file '{path}' does not exist.");
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return Parse(doc.RootElement);
        }
        catch (JsonException ex)
        {
            throw new ScaffoldException("INVALID_SPEC", $"The spec file '{path}' is not valid JSON: {ex.Message}");
        }
    }

    public static MappingSpec Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw Invalid("", "the spec must be a JSON object with 'datasources' and 'bindings'.");
        }

        var sources = new List<DataSourceSpec>();
        var i = 0;
        foreach (var d in Items(root, "datasources"))
        {
            sources.Add(DataSource(d, $"datasources[{i++}]"));
        }

        var bindings = new List<KeyValuePair<string, string>>();
        if (root.TryGetProperty("bindings", out var b) && b.ValueKind != JsonValueKind.Null)
        {
            if (b.ValueKind != JsonValueKind.Object)
            {
                throw Invalid("bindings", "'bindings' must be an object of model path → formula.");
            }

            foreach (var p in b.EnumerateObject())
            {
                bindings.Add(new(p.Name.Trim('/'), p.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.Value.GetString())
                    ? p.Value.GetString()!
                    : throw Invalid($"bindings['{p.Name}']", "the formula must be a string that is not empty.")));
            }
        }

        var types = new Dictionary<string, ErType>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("types", out var t) && t.ValueKind != JsonValueKind.Null)
        {
            if (t.ValueKind != JsonValueKind.Object)
            {
                throw Invalid("types", "'types' must be an object of data source path → type.");
            }

            foreach (var p in t.EnumerateObject())
            {
                types[p.Name] = p.Value.ValueKind == JsonValueKind.String && ModelSpec.Types.TryGetValue(p.Value.GetString()!, out var code)
                    ? (ErType)code
                    : throw Invalid($"types['{p.Name}']", $"use one of: {string.Join(", ", ModelSpec.Types.Keys)}.");
            }
        }

        var spec = new MappingSpec(sources, bindings, types);
        spec.Check();
        return spec;
    }

    private static DataSourceSpec DataSource(JsonElement d, string at)
    {
        if (d.ValueKind != JsonValueKind.Object)
        {
            throw Invalid(at, "a data source must be a JSON object.");
        }

        var name = String(d, "name", at) ?? throw Invalid(at, "'name' is missing.");
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.IndexOfAny(['\'', '"']) >= 0)
        {
            throw Invalid(at, $"the name '{name}' is empty, starts or ends with a space, or has a quote.");
        }

        at = $"{at} ({name})";
        var kinds = KindKeys.Where(k => d.TryGetProperty(k.Key, out var v) && v.ValueKind != JsonValueKind.Null && v.ValueKind != JsonValueKind.False).ToList();
        if (kinds.Count != 1)
        {
            throw Invalid(at, $"give exactly one of: {string.Join(", ", KindKeys.Select(k => k.Key))}.");
        }

        var (key, kind) = kinds[0];
        var value = kind == DataSourceKind.Container ? null : String(d, key, at);
        if (kind != DataSourceKind.Container && string.IsNullOrWhiteSpace(value))
        {
            throw Invalid(at, $"'{key}' must be a string that is not empty.");
        }

        var parent = String(d, "parent", at)?.Trim('/');
        List<string>? fields = null;
        List<AggregationSpec>? aggregations = null;
        if (kind == DataSourceKind.GroupBy)
        {
            fields = [.. Items(d, "fields").Select((f, j) => f.ValueKind == JsonValueKind.String
                ? f.GetString()!
                : throw Invalid($"{at}.fields[{j}]", "a field must be a string (a path under the list)."))];
            aggregations = [];
            var j = 0;
            foreach (var a in Items(d, "aggregations"))
            {
                var aat = $"{at}.aggregations[{j++}]";
                var function = String(a, "function", aat) ?? "sum";
                if (!AggregationCodes.ContainsKey(function))
                {
                    throw Invalid(aat, $"unknown function '{function}'. Use one of: {string.Join(", ", AggregationCodes.Keys)}.");
                }

                var field = String(a, "field", aat) ?? throw Invalid(aat, "'field' is missing.");
                aggregations.Add(new AggregationSpec(String(a, "name", aat) ?? field.Split('/')[^1], function.ToLowerInvariant(), field));
            }

            if (fields.Count == 0)
            {
                throw Invalid(at, "a group-by needs at least one field in 'fields'.");
            }
        }
        else if (d.TryGetProperty("fields", out _) || d.TryGetProperty("aggregations", out _))
        {
            throw Invalid(at, "'fields' and 'aggregations' are only for a groupBy data source.");
        }

        return new DataSourceSpec(name, string.IsNullOrEmpty(parent) ? null : parent, kind, value,
            Bool(d, "rdp", at), Bool(d, "crossCompany", at), Bool(d, "askForQuery", at), fields, aggregations);
    }

    private void Check()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in DataSources)
        {
            if (!paths.Add(d.Path))
            {
                throw Invalid(d.Path, "two data sources have this path.");
            }

            if (d.Rdp && d.Kind != DataSourceKind.Object)
            {
                throw Invalid(d.Path, "'rdp' is only for an object data source.");
            }

            if ((d.CrossCompany || d.AskForQuery) && d.Kind != DataSourceKind.TableRecords)
            {
                throw Invalid(d.Path, "'crossCompany' and 'askForQuery' are only for a tableRecords data source.");
            }
        }

        // A parent is a data source or a path under one (a calculated field under a record).
        foreach (var d in DataSources.Where(d => d.Parent is not null))
        {
            if (!DataSources.Any(p => d.Parent!.Equals(p.Path, StringComparison.OrdinalIgnoreCase)
                    || d.Parent!.StartsWith(p.Path + "/", StringComparison.OrdinalIgnoreCase)))
            {
                throw Invalid(d.Path, $"the parent '{d.Parent}' is not a data source of the spec.");
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, _) in Bindings)
        {
            if (!seen.Add(path))
            {
                throw Invalid($"bindings['{path}']", "the model path is bound two times.");
            }
        }
    }

    private static IEnumerable<JsonElement> Items(JsonElement e, string property)
    {
        if (!e.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        return value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().ToList()
            : throw Invalid(property, $"'{property}' must be an array.");
    }

    private static string? String(JsonElement e, string property, string at)
    {
        if (!e.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : throw Invalid(at, $"'{property}' must be a string.");
    }

    private static bool Bool(JsonElement e, string property, string at)
    {
        if (!e.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return false;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Invalid(at, $"'{property}' must be true or false."),
        };
    }

    private static ScaffoldException Invalid(string at, string message) =>
        new("INVALID_SPEC", at.Length == 0 ? $"Mapping spec: {message}" : $"Mapping spec, {at}: {message}");
}
