using System.Text.Json;
using D365FO.Er.Cli.Formulas;
using D365FO.Er.Cli.Tools;

namespace D365FO.Er.Cli.Scaffolding;

/// <summary>
/// The ER type of a table field or a method result, and what it points to: the table of a
/// record, the class of an object, the enum of an enum value.
/// </summary>
public sealed record AotMember(ErType Type, string? Table = null, string? Class = null, string? Enum = null);

/// <summary>A table: its fields, its methods and its relations (relation name → related table).</summary>
public sealed record AotTable(
    string Name,
    IReadOnlyDictionary<string, AotMember> Fields,
    IReadOnlyDictionary<string, AotMember> Methods,
    IReadOnlyDictionary<string, string> Relations);

/// <summary>A class: its methods.</summary>
public sealed record AotClass(string Name, IReadOnlyDictionary<string, AotMember> Methods);

/// <summary>Gives the AOT facts that are needed to type data source paths.</summary>
public interface IAotTypes
{
    AotTable? Table(string name);

    AotClass? Class(string name);
}

/// <summary>Reads tables and classes through d365fo (FIELD_GAPS 70: three calls are needed for one table).</summary>
public sealed class D365foAotTypes(IToolRunner tools, string d365fo) : IAotTypes
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

    // Fields that every table has and that 'get table' does not list.
    private static readonly Dictionary<string, ErType> SystemFields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["RecId"] = ErType.Int64, ["TableId"] = ErType.Integer, ["DataAreaId"] = ErType.String, ["Partition"] = ErType.Int64,
        ["RecVersion"] = ErType.Integer, ["CreatedDateTime"] = ErType.DateTime, ["ModifiedDateTime"] = ErType.DateTime,
        ["CreatedBy"] = ErType.String, ["ModifiedBy"] = ErType.String,
    };

    // Kernel EDTs have no AOT file, so 'get batch' does not know them (FIELD_GAPS 67).
    private static readonly Dictionary<string, ErType> KernelEdts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["RecId"] = ErType.Int64, ["DataAreaId"] = ErType.String, ["TableId"] = ErType.Integer, ["FieldId"] = ErType.Integer,
        ["ClassName"] = ErType.String, ["EnumName"] = ErType.String,
    };

    private readonly Dictionary<string, AotTable?> _tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AotClass?> _classes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AotMember?> _edts = new(StringComparer.OrdinalIgnoreCase);

    public static D365foAotTypes? Create(IToolRunner tools) =>
        tools.Find("d365fo") is { } path ? new D365foAotTypes(tools, path) : null;

    public AotTable? Table(string name)
    {
        if (_tables.TryGetValue(name, out var known))
        {
            return known;
        }

        AotTable? table = null;
        if (Run(["get", "table", name, "--brief", "--output", "json"]) is { } brief
            && Run(["get", "table", name, "--include", "methods", "--output", "json"]) is { } full)
        {
            var fields = new Dictionary<string, AotMember>(StringComparer.OrdinalIgnoreCase);
            foreach (var (field, type) in SystemFields)
            {
                fields[field] = new AotMember(type);
            }

            foreach (var f in Array(brief, "fields"))
            {
                var type = Str(f, "type") ?? "";
                var enumType = Str(f, "enumType");
                fields[Str(f, "name") ?? ""] = type.Equals("Enum", StringComparison.OrdinalIgnoreCase)
                    ? Member("Enum", enumType ?? "")
                    : new AotMember(BaseType(type) ?? ErType.Any);
            }

            var relations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in Array(brief, "relations"))
            {
                if (Str(r, "name") is { } relation && Str(r, "relatedTable") is { } related)
                {
                    relations[relation] = related;
                }
            }

            table = new AotTable(name, fields, Methods(Array(full, "Methods")), relations);
        }

        return _tables[name] = table;
    }

    public AotClass? Class(string name)
    {
        if (_classes.TryGetValue(name, out var known))
        {
            return known;
        }

        var json = Run(["get", "class", name, "--output", "json"]);
        return _classes[name] = json is { } c ? new AotClass(name, Methods(Array(c, "Methods"))) : null;
    }

    private Dictionary<string, AotMember> Methods(IReadOnlyList<JsonElement> methods)
    {
        var result = new Dictionary<string, AotMember>(StringComparer.OrdinalIgnoreCase);
        var returns = methods
            .Where(m => m.TryGetProperty("ReturnType", out var r) && r.ValueKind == JsonValueKind.Object)
            .Select(m => (Name: Str(m, "Name") ?? "", Kind: Str(m.GetProperty("ReturnType"), "Type") ?? "", TypeName: Str(m.GetProperty("ReturnType"), "TypeName") ?? ""))
            .Where(m => m.Name.Length > 0)
            .ToList();

        // The base types of the EDTs, in one call.
        LoadEdts(returns.Where(r => r.Kind.Equals("ExtendedDataType", StringComparison.OrdinalIgnoreCase)).Select(r => r.TypeName));
        foreach (var (name, kind, typeName) in returns)
        {
            if (kind.Equals("ExtendedDataType", StringComparison.OrdinalIgnoreCase))
            {
                result[name] = _edts.GetValueOrDefault(typeName) ?? new AotMember(ErType.Any);
            }
            else if (Member(kind, typeName) is { Type: not ErType.Void } member)
            {
                result[name] = member;
            }
        }

        return result;
    }

    /// <summary>The ER type of an X++ type: kind is what d365fo gives (Record, Class, Enum, String ...).</summary>
    private static AotMember Member(string kind, string typeName)
    {
        if (BaseType(typeName) is { } primitive)
        {
            return new AotMember(primitive);
        }

        return kind.ToLowerInvariant() switch
        {
            "record" => new AotMember(ErType.Record, Table: typeName),
            "class" => new AotMember(ErType.Record, Class: typeName),
            "enum" => new AotMember(ErType.Enum, Enum: typeName),
            "void" => new AotMember(ErType.Void),
            _ => new AotMember(BaseType(kind) ?? ErType.Any),
        };
    }

    /// <summary>The ER type of an X++ primitive or base type name, or null.</summary>
    private static ErType? BaseType(string name) => name.ToLowerInvariant() switch
    {
        "str" or "string" => ErType.String,
        "real" => ErType.Real,
        "int" or "integer" => ErType.Integer,
        "int64" => ErType.Int64,
        "date" => ErType.Date,
        "utcdatetime" or "datetime" => ErType.DateTime,
        "time" or "timeofday" => ErType.Integer,
        "boolean" => ErType.Boolean,
        "container" => ErType.Container,
        "guid" => ErType.Guid,
        "void" => ErType.Void,
        _ => null,
    };

    private void LoadEdts(IEnumerable<string> names)
    {
        var wanted = names.Where(n => n.Length > 0 && !_edts.ContainsKey(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var chunk in wanted.Chunk(10)) // get batch takes at most 10 objects
        {
            foreach (var n in chunk)
            {
                _edts[n] = KernelEdts.TryGetValue(n, out var kernel) ? new AotMember(kernel) : null;
            }

            if (Run(["get", "batch", .. chunk.Select(n => "edt:" + n), "--output", "json"]) is not { } json)
            {
                continue;
            }

            foreach (var item in Array(json, "items"))
            {
                if (Str(item, "name") is not { } name || !item.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var baseType = Str(data, "baseType") ?? "";
                _edts[name] = baseType.Equals("Enum", StringComparison.OrdinalIgnoreCase)
                    ? new AotMember(ErType.Enum, Enum: Str(data, "enumType"))
                    : BaseType(baseType) is { } t ? new AotMember(t) : null;
            }
        }
    }

    /// <summary>The value names of an enum, or null when d365fo does not know it.</summary>
    public IReadOnlyList<string>? EnumValues(string name) =>
        Run(["get", "enum", name, "--output", "json"]) is { } data
            ? [.. Array(data, "EnumValues").Select(v => Str(v, "Name")).OfType<string>()]
            : null;

    private JsonElement? Run(IReadOnlyList<string> arguments)
    {
        var result = tools.Run(d365fo, arguments, Timeout);
        if (result.TimedOut || string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            return null;
        }

        try
        {
            var json = JsonDocument.Parse(result.StandardOutput).RootElement;
            return json.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True && json.TryGetProperty("data", out var data)
                ? data
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IReadOnlyList<JsonElement> Array(JsonElement e, string property) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(property, out var a) && a.ValueKind == JsonValueKind.Array
            ? [.. a.EnumerateArray()]
            : [];

    private static string? Str(JsonElement e, string property) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
