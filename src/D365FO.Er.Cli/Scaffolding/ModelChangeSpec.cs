using System.Text.Json;

namespace D365FO.Er.Cli.Scaffolding;

/// <summary>
/// A label in a change spec: one text in the language of the command (<see cref="Text"/>), or
/// texts by language (<see cref="Texts"/>). An application label (@SYS123) is a reference.
/// </summary>
public sealed record LabelChange(string? Text, IReadOnlyDictionary<string, string>? Texts);

/// <summary>A field to add to a record (or to check, when it exists).</summary>
public sealed record FieldChange(string Name, int Type, string? Of, LabelChange? Label);

/// <summary>A record to add fields to, or a new record.</summary>
public sealed record RecordChange(string Name, bool Root, IReadOnlyList<FieldChange> Fields);

/// <summary>An enum value to add.</summary>
public sealed record EnumValueChange(string Name, LabelChange? Label);

/// <summary>An enum to add values to, or a new enum.</summary>
public sealed record EnumChange(string Name, IReadOnlyList<EnumValueChange> Values);

/// <summary>
/// The changes to a data model, read from a JSON file. The keys are the ones of a model spec
/// (they add, or leave alone what exists), plus "labels" and "remove":
/// <code>
/// { "records": [ { "name": "Invoice", "fields": [ { "name": "DeliveryTerms", "type": "string", "label": "@SYS10091" } ] } ],
///   "enums": [ { "name": "InvoiceStatus", "values": [ "Cancelled" ] } ],
///   "labels": { "Invoice/Amount": { "en-us": "Amount", "sv": "Belopp" } },
///   "remove": { "fields": [ "Invoice/OldField" ], "records": [ "OldRecord" ],
///               "enumValues": [ "InvoiceStatus/Old" ], "enums": [ "OldEnum" ] } }
/// </code>
/// </summary>
public sealed record ModelChangeSpec(
    IReadOnlyList<RecordChange> Records,
    IReadOnlyList<EnumChange> Enums,
    IReadOnlyList<KeyValuePair<string, LabelChange>> Labels,
    IReadOnlyList<string> RemoveFields,
    IReadOnlyList<string> RemoveRecords,
    IReadOnlyList<string> RemoveEnumValues,
    IReadOnlyList<string> RemoveEnums)
{
    private static readonly string[] TopKeys = ["records", "enums", "labels", "remove"];
    private static readonly string[] RemoveKeys = ["fields", "records", "enumValues", "enums"];

    public static ModelChangeSpec Load(string path)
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

    public static ModelChangeSpec Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw Invalid("", "the spec must be a JSON object with 'records', 'enums', 'labels' or 'remove'.");
        }

        Known(root, TopKeys, "");

        var records = new List<RecordChange>();
        var i = 0;
        foreach (var r in Array(root, "records", ""))
        {
            var at = $"records[{i++}]";
            Known(r, ["name", "root", "fields"], at);
            var fields = new List<FieldChange>();
            var j = 0;
            foreach (var f in Array(r, "fields", at))
            {
                var fat = $"{at}.fields[{j++}]";
                Known(f, ["name", "type", "of", "label"], fat);
                var typeName = String(f, "type", fat) ?? throw Invalid(fat, "'type' is missing.");
                if (!ModelSpec.Types.TryGetValue(typeName, out var type))
                {
                    throw Invalid(fat, $"unknown type '{typeName}'. Use one of: {string.Join(", ", ModelSpec.Types.Keys)}.");
                }

                var of = String(f, "of", fat);
                var needs = type switch { 9 => "enum", 10 or 11 => "record", _ => null };
                if (needs is null && of is not null)
                {
                    throw Invalid(fat, "'of' is only for enum, record and list fields.");
                }

                if (needs is not null && of is null)
                {
                    throw Invalid(fat, $"give the {needs} in 'of'.");
                }

                fields.Add(new FieldChange(Name(f, fat), type, of, Label(f, "label", fat)));
            }

            if (fields.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
            {
                throw Invalid(at, $"the field '{twice.Key}' is in the list twice.");
            }

            records.Add(new RecordChange(Name(r, at), r.TryGetProperty("root", out var isRoot) && isRoot.ValueKind == JsonValueKind.True, fields));
        }

        var enums = new List<EnumChange>();
        i = 0;
        foreach (var e in Array(root, "enums", ""))
        {
            var at = $"enums[{i++}]";
            Known(e, ["name", "values"], at);
            var values = new List<EnumValueChange>();
            var j = 0;
            foreach (var v in Array(e, "values", at))
            {
                var vat = $"{at}.values[{j++}]";
                if (v.ValueKind == JsonValueKind.String)
                {
                    values.Add(new EnumValueChange(ModelSpec.CheckName(v.GetString()!, vat), null));
                }
                else
                {
                    Known(v, ["name", "label"], vat);
                    values.Add(new EnumValueChange(Name(v, vat), Label(v, "label", vat)));
                }
            }

            enums.Add(new EnumChange(Name(e, at), values));
        }

        var labels = new List<KeyValuePair<string, LabelChange>>();
        if (root.TryGetProperty("labels", out var l) && l.ValueKind != JsonValueKind.Null)
        {
            if (l.ValueKind != JsonValueKind.Object)
            {
                throw Invalid("labels", "'labels' must be an object of path → label.");
            }

            foreach (var p in l.EnumerateObject())
            {
                labels.Add(new(p.Name, Label(l, p.Name, $"labels.{p.Name}")!));
            }
        }

        List<string> fieldsToRemove = [], recordsToRemove = [], valuesToRemove = [], enumsToRemove = [];
        if (root.TryGetProperty("remove", out var remove) && remove.ValueKind != JsonValueKind.Null)
        {
            if (remove.ValueKind != JsonValueKind.Object)
            {
                throw Invalid("remove", "'remove' must be an object with 'fields', 'records', 'enumValues' or 'enums'.");
            }

            Known(remove, RemoveKeys, "remove");
            fieldsToRemove = Strings(remove, "fields", "remove");
            recordsToRemove = Strings(remove, "records", "remove");
            valuesToRemove = Strings(remove, "enumValues", "remove");
            enumsToRemove = Strings(remove, "enums", "remove");
        }

        var spec = new ModelChangeSpec(records, enums, labels, fieldsToRemove, recordsToRemove, valuesToRemove, enumsToRemove);
        if (spec.Records.Count + spec.Enums.Count + spec.Labels.Count + fieldsToRemove.Count + recordsToRemove.Count
            + valuesToRemove.Count + enumsToRemove.Count == 0)
        {
            throw Invalid("", "the spec has no changes.");
        }

        return spec;
    }

    private static LabelChange? Label(JsonElement e, string property, string at)
    {
        if (!e.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            return string.IsNullOrWhiteSpace(value.GetString())
                ? throw Invalid(at, "the label is empty.")
                : new LabelChange(value.GetString(), null);
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            throw Invalid(at, "a label is a text, or an object of language → text (\"en-us\": \"...\").");
        }

        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in value.EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.Value.GetString()))
            {
                throw Invalid(at, $"the text for '{p.Name}' must be a text that is not empty.");
            }

            texts[p.Name] = p.Value.GetString()!;
        }

        return texts.Count == 0 ? throw Invalid(at, "give at least one language.") : new LabelChange(null, texts);
    }

    private static void Known(JsonElement e, string[] keys, string at)
    {
        if (e.ValueKind != JsonValueKind.Object)
        {
            throw Invalid(at, "this must be a JSON object.");
        }

        foreach (var p in e.EnumerateObject())
        {
            if (!keys.Contains(p.Name, StringComparer.Ordinal))
            {
                throw Invalid(at, $"unknown key '{p.Name}'. Valid keys: {string.Join(", ", keys)}.");
            }
        }
    }

    private static List<string> Strings(JsonElement e, string property, string at)
    {
        var list = new List<string>();
        foreach (var v in Array(e, property, at))
        {
            if (v.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(v.GetString()))
            {
                throw Invalid($"{at}.{property}", "each item must be a text that is not empty.");
            }

            list.Add(v.GetString()!.Trim());
        }

        return list;
    }

    private static string Name(JsonElement e, string at) =>
        ModelSpec.CheckName(String(e, "name", at) ?? throw Invalid(at, "'name' is missing."), at);

    private static string? String(JsonElement e, string property, string at)
    {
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
        if (!e.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        return value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().ToList()
            : throw Invalid(at, $"'{property}' must be an array.");
    }

    private static ScaffoldException Invalid(string at, string message) =>
        new("INVALID_SPEC", at.Length == 0 ? $"Change spec: {message}" : $"Change spec, {at}: {message}");
}
