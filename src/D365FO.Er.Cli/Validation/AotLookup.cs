using System.Collections.Concurrent;
using System.Text.Json;
using D365FO.Er.Cli.Tools;

namespace D365FO.Er.Cli.Validation;

/// <summary>What d365fo knows about an AOT name.</summary>
/// <param name="Status">found, kernel, notFound, or unknown (d365fo could not answer).</param>
/// <param name="Kind">The AOT kind it was found as: Table, View, DataEntity, Map, Class, Enum, EDT.</param>
/// <param name="Name">The name with its AOT casing.</param>
public sealed record AotAnswer(string Status, string? Kind = null, string? Name = null, string? Model = null);

/// <summary>
/// Looks up AOT names through d365fo. AOT names are case-insensitive, but 'd365fo get'
/// matches case-sensitively and has no map kind (FIELD_GAPS 67), so a name that 'get'
/// does not find is searched with 'search batch' and matched without case.
/// </summary>
public sealed class AotLookup(IToolRunner tools, string d365fo)
{
    private const int BatchSize = 10;
    private const int Parallel = 4;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

    // X++ kernel types: they have no AOT XML, so d365fo does not know them.
    private static readonly Dictionary<string, HashSet<string>> Kernel = new()
    {
        ["class"] = new(StringComparer.OrdinalIgnoreCase)
            { "Object", "BinData", "DateTimeUtil", "xApplication", "xInfo", "xSession", "xGlobal", "xCompany", "xRecord", "xClassFactory" },
        ["table"] = new(StringComparer.OrdinalIgnoreCase) { "Common", "DataArea", "UserInfo" },
        ["edt"] = new(StringComparer.OrdinalIgnoreCase) { "RecId", "DataAreaId", "ClassName", "EnumName", "TableId", "FieldId" },
        ["enum"] = new(StringComparer.OrdinalIgnoreCase) { "NoYes", "Timezone", "DialogButton", "Exception", "AccessType", "DateFormat" },
    };

    // The AOT kinds an ER data source can name, by the kind it asks for.
    private static readonly Dictionary<string, string[]> SearchKinds = new()
    {
        ["table"] = ["Table", "View", "DataEntity", "Map"],
        ["class"] = ["Class"],
        ["enum"] = ["Enum"],
        ["edt"] = ["EDT", "Enum"],
    };

    private readonly ConcurrentDictionary<(string, string), AotAnswer> _answers = new();

    public static AotLookup? Create(IToolRunner tools) =>
        tools.Find("d365fo") is { } path ? new AotLookup(tools, path) : null;

    /// <summary>Looks up names. <paramref name="kind"/> is table, class, enum or edt (an EDT may also be an enum).</summary>
    public IReadOnlyDictionary<(string Kind, string Name), AotAnswer> Check(IEnumerable<(string Kind, string Name)> names)
    {
        var wanted = names.Distinct().Where(n => !_answers.ContainsKey(n)).ToList();

        // An ER user parameter can name a kernel enum as its EDT (NoYes), so any kernel kind counts.
        foreach (var n in wanted.Where(n => Kernel.Values.Any(k => k.Contains(n.Name))))
        {
            _answers[n] = new AotAnswer("kernel", Name: n.Name);
        }

        // 1. get batch, with the name as written.
        var toGet = wanted.Where(n => !_answers.ContainsKey(n)).ToList();
        RunAll(toGet.Chunk(BatchSize), chunk =>
        {
            var json = Run(["get", "batch", .. chunk.Select(n => $"{n.Kind}:{n.Name}"), "--output", "json"]);
            var items = json?.GetProperty("data").GetProperty("items").EnumerateArray().ToList() ?? [];
            foreach (var (n, item) in chunk.Zip(items))
            {
                if (item.GetProperty("ok").GetBoolean())
                {
                    _answers[n] = new AotAnswer("found", Capital(n.Kind), n.Name, Model(item));
                }
            }
        });

        // 2. search batch for the rest: other casing, views, data entities, maps, or an EDT that is an enum.
        var toSearch = wanted.Where(n => !_answers.ContainsKey(n)).ToList();
        foreach (var group in toSearch.GroupBy(n => n.Kind))
        {
            var kinds = SearchKinds[group.Key];
            RunAll(group.Chunk(BatchSize), chunk =>
            {
                var json = Run(["search", "batch", .. chunk.Select(n => n.Name),
                    "--kind", string.Join(',', kinds.Select(k => k.ToLowerInvariant())), "--limit", "2000", "--output", "json"]);
                if (json is null)
                {
                    foreach (var n in chunk) { _answers[n] = new AotAnswer("unknown"); }
                    return;
                }

                foreach (var (n, result) in chunk.Zip(json.Value.GetProperty("data").GetProperty("results").EnumerateArray()))
                {
                    var match = result.GetProperty("items").EnumerateArray()
                        .Where(i => string.Equals(i.GetProperty("name").GetString(), n.Name, StringComparison.OrdinalIgnoreCase)
                            && kinds.Contains(i.GetProperty("kind").GetString(), StringComparer.OrdinalIgnoreCase))
                        .OrderBy(i => Array.FindIndex(kinds, k => k.Equals(i.GetProperty("kind").GetString(), StringComparison.OrdinalIgnoreCase)))
                        .Select(i => (JsonElement?)i)
                        .FirstOrDefault();

                    // Search stops at 1,000 hits and does not rank exact matches first:
                    // for a common name, no match does not prove that the name is wrong.
                    _answers[n] = match is { } m
                        ? new AotAnswer("found", m.GetProperty("kind").GetString(), m.GetProperty("name").GetString(),
                            m.TryGetProperty("model", out var model) ? model.GetString() : null)
                        : result.GetProperty("count").GetInt32() >= 1000 ? new AotAnswer("unknown") : new AotAnswer("notFound");
                }
            });
        }

        // A failed d365fo call leaves no answer.
        foreach (var n in wanted.Where(n => !_answers.ContainsKey(n)))
        {
            _answers[n] = new AotAnswer("unknown");
        }

        return names.Distinct().ToDictionary(n => n, n => _answers[n]);
    }

    private static string? Model(JsonElement item)
    {
        if (!item.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var holder in new[] { data }.Concat(data.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object).Select(p => p.Value)))
        {
            if (holder.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.String)
            {
                return model.GetString();
            }
        }

        return null;
    }

    private static string Capital(string kind) => kind == "edt" ? "EDT" : char.ToUpperInvariant(kind[0]) + kind[1..];

    private static void RunAll<T>(IEnumerable<T[]> chunks, Action<T[]> action) =>
        System.Threading.Tasks.Parallel.ForEach(chunks, new ParallelOptions { MaxDegreeOfParallelism = Parallel }, action);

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
            return json.TryGetProperty("ok", out var ok) && ok.GetBoolean() ? json : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
