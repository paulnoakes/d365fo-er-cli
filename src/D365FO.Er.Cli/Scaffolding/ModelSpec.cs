using System.Text.Json;

namespace D365FO.Er.Cli.Scaffolding;

/// <summary>A field of a record in a model spec. Type is the LFDataItemType code.</summary>
public sealed record FieldSpec(string Name, int Type, string? Of, string? Label);

/// <summary>A record type of a model spec.</summary>
public sealed record RecordSpec(string Name, bool Root, IReadOnlyList<FieldSpec> Fields);

/// <summary>A value of a model enumeration.</summary>
public sealed record EnumValueSpec(string Name, string? Label);

/// <summary>An enumeration of a model spec.</summary>
public sealed record EnumSpec(string Name, IReadOnlyList<EnumValueSpec> Values);

/// <summary>
/// The records and enumerations of a new data model, read from a JSON file:
/// <code>
/// { "records": [ { "name": "Invoice", "root": true, "fields": [
///       { "name": "Number", "type": "string", "label": "Invoice number" },
///       { "name": "Lines", "type": "list", "of": "Line" } ] },
///     { "name": "Line", "fields": [ { "name": "Amount", "type": "real" } ] } ],
///   "enums": [ { "name": "Status", "values": [ "Open", { "name": "Closed", "label": "Closed" } ] } ] }
/// </code>
/// </summary>
public sealed record ModelSpec(IReadOnlyList<RecordSpec> Records, IReadOnlyList<EnumSpec> Enums)
{
    /// <summary>Spec type names → LFDataItemType codes (docs/er-xml/enums.md).</summary>
    public static readonly IReadOnlyDictionary<string, int> Types = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["boolean"] = 1, ["guid"] = 2, ["int64"] = 3, ["integer"] = 4, ["int"] = 4, ["real"] = 5, ["string"] = 6,
        ["date"] = 7, ["time"] = 8, ["enum"] = 9, ["record"] = 10, ["list"] = 11, ["recordlist"] = 11,
        ["container"] = 13, ["datetime"] = 14,
    };

    /// <summary>A model with one empty root record.</summary>
    public static ModelSpec Empty(string root) => new([new RecordSpec(root, true, [])], []);

    public static ModelSpec Load(string path)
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

    public static ModelSpec Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw Invalid("", "the spec must be a JSON object with 'records' and, if needed, 'enums'.");
        }

        var records = new List<RecordSpec>();
        var i = 0;
        foreach (var r in Array(root, "records", ""))
        {
            var at = $"records[{i++}]";
            var fields = new List<FieldSpec>();
            var j = 0;
            foreach (var f in Array(r, "fields", at))
            {
                var fat = $"{at}.fields[{j++}]";
                var typeName = String(f, "type", fat) ?? throw Invalid(fat, "'type' is missing.");
                if (!Types.TryGetValue(typeName, out var type))
                {
                    throw Invalid(fat, $"unknown type '{typeName}'. Use one of: {string.Join(", ", Types.Keys)}.");
                }

                fields.Add(new FieldSpec(Name(f, fat), type, String(f, "of", fat), String(f, "label", fat)));
            }

            records.Add(new RecordSpec(Name(r, at), r.TryGetProperty("root", out var isRoot) && isRoot.ValueKind == JsonValueKind.True, fields));
        }

        var enums = new List<EnumSpec>();
        i = 0;
        foreach (var e in Array(root, "enums", ""))
        {
            var at = $"enums[{i++}]";
            var values = new List<EnumValueSpec>();
            var j = 0;
            foreach (var v in Array(e, "values", at))
            {
                var vat = $"{at}.values[{j++}]";
                values.Add(v.ValueKind == JsonValueKind.String
                    ? new EnumValueSpec(CheckName(v.GetString()!, vat), null)
                    : new EnumValueSpec(Name(v, vat), String(v, "label", vat)));
            }

            enums.Add(new EnumSpec(Name(e, at), values));
        }

        var spec = new ModelSpec(records, enums);
        spec.Check();
        return spec;
    }

    /// <summary>Checks the references between records and enums, and that names are unique.</summary>
    private void Check()
    {
        if (Records.Count == 0)
        {
            throw Invalid("records", "give at least one record.");
        }

        if (!Records.Any(r => r.Root))
        {
            throw Invalid("records", "mark at least one record with \"root\": true.");
        }

        var kinds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in Records.Select(r => (r.Name, Kind: "record")).Concat(Enums.Select(e => (e.Name, Kind: "enum"))))
        {
            if (!kinds.TryAdd(name.Name, name.Kind))
            {
                throw Invalid(name.Name, "two records or enums have this name.");
            }
        }

        foreach (var r in Records)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in r.Fields)
            {
                var at = $"{r.Name}.{f.Name}";
                if (!seen.Add(f.Name))
                {
                    throw Invalid(at, "the record has two fields with this name.");
                }

                var needs = f.Type switch { 9 => "enum", 10 or 11 => "record", _ => null };
                if (needs is null)
                {
                    if (f.Of is not null)
                    {
                        throw Invalid(at, "'of' is only for enum, record and list fields.");
                    }

                    continue;
                }

                if (f.Of is null)
                {
                    throw Invalid(at, $"give the {needs} in 'of'.");
                }

                if (!kinds.TryGetValue(f.Of, out var kind) || kind != needs)
                {
                    throw Invalid(at, $"'{f.Of}' is not one of the spec's {needs}s.");
                }
            }
        }

        foreach (var e in Enums)
        {
            if (e.Values.Count == 0)
            {
                throw Invalid(e.Name, "give at least one value.");
            }

            if (e.Values.GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            {
                throw Invalid(e.Name, "two values have the same name.");
            }
        }
    }

    /// <summary>The name of a record, field or enum: not empty, and no characters that break paths or formulas.</summary>
    public static string CheckName(string name, string at)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim())
        {
            throw Invalid(at, $"the name '{name}' is empty or starts or ends with a space.");
        }

        if (name.IndexOfAny(['/', '\\', '.', '\'', '"']) >= 0)
        {
            throw Invalid(at, $"the name '{name}' has a character that ER paths or formulas use (/ \\ . ' \").");
        }

        return name;
    }

    private static string Name(JsonElement e, string at) =>
        CheckName(String(e, "name", at) ?? throw Invalid(at, "'name' is missing."), at);

    private static string? String(JsonElement e, string property, string at)
    {
        if (e.ValueKind != JsonValueKind.Object)
        {
            throw Invalid(at, "this must be a JSON object.");
        }

        if (!e.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : throw Invalid(at, $"'{property}' must be a string.");
    }

    private static IEnumerable<JsonElement> Array(JsonElement e, string property, string at)
    {
        if (e.ValueKind != JsonValueKind.Object)
        {
            throw Invalid(at, "this must be a JSON object.");
        }

        if (!e.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        return value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().ToList()
            : throw Invalid(at, $"'{property}' must be an array.");
    }

    private static ScaffoldException Invalid(string at, string message) =>
        new("INVALID_SPEC", at.Length == 0 ? $"Model spec: {message}" : $"Model spec, {at}: {message}");
}
