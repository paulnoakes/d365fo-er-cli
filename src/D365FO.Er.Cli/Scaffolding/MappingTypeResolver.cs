using D365FO.Er.Cli.Formulas;

namespace D365FO.Er.Cli.Scaffolding;

/// <summary>
/// Gives the types of the data source paths of a mapping spec, for the formula compiler.
/// A path starts at a data source of the spec. The rest of the path goes through:
/// <list type="bullet">
/// <item>a "Table" data source: its methods ('find()'); a "Table records" data source: a list of records;</item>
/// <item>record fields, table methods and relations ('>Relations'.Name), from d365fo;</item>
/// <item>class methods; for an RDP object (rdp: true), a method that gives a table record is a record list;</item>
/// <item>enum values;</item>
/// <item>a calculated field: a path under it goes on from the path its formula gives (FIRSTORNULL(list) → list);</item>
/// <item>a group-by: a list of groups, each with grouped.Field, aggregated.Name and lines.</item>
/// </list>
/// The spec's "types" come first, for an exact path.
/// </summary>
public sealed class MappingTypeResolver : ITypeResolver
{
    private const int MaxDepth = 32;

    private readonly MappingSpec _spec;
    private readonly IAotTypes? _aot;
    private readonly Dictionary<string, DataSourceSpec> _sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CompiledFormula?> _compiled = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FormulaException> _errors = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _compiling = new(StringComparer.OrdinalIgnoreCase);
    private int _depth;

    public MappingTypeResolver(MappingSpec spec, IAotTypes? aot)
    {
        _spec = spec;
        _aot = aot;
        foreach (var d in spec.DataSources)
        {
            _sources[d.Path] = d;
        }
    }

    /// <summary>What a path is: its type, and what a step under it goes through.</summary>
    private sealed record Node(
        ErType Type,
        string? Table = null,
        string? StaticTable = null,
        string? Class = null,
        bool Rdp = false,
        string? EnumSource = null,
        string? RelationsOf = null,
        IReadOnlyList<string>? Alias = null,
        DataSourceSpec? Group = null,
        string? GroupPart = null);

    public ErType? Resolve(IReadOnlyList<string> path) => Find(path)?.Type;

    public ErType? ResolveCall(IReadOnlyList<string> path) => Find(path)?.Type;

    /// <summary>Compiles the formula of a calculated field (once). Throws the compile error.</summary>
    public CompiledFormula Compile(DataSourceSpec source)
    {
        if (TryCompile(source) is { } compiled)
        {
            return compiled;
        }

        throw _errors.TryGetValue(source.Path, out var error)
            ? error
            : new FormulaException("UNKNOWN_PATH", $"The formula of '{source.Path}' uses itself.", 0);
    }

    /// <summary>Splits an ER path ('a/b\/c') into names ('a', 'b/c').</summary>
    public static List<string> Split(string path) => FormulaCompiler.SplitItemPath(path);

    private CompiledFormula? TryCompile(DataSourceSpec source)
    {
        if (_compiled.TryGetValue(source.Path, out var done))
        {
            return done;
        }

        if (!_compiling.Add(source.Path))
        {
            return null;
        }

        try
        {
            var compiler = new FormulaCompiler(this, source.Parent is null ? [] : Split(source.Parent));
            return _compiled[source.Path] = compiler.Compile(source.Value!);
        }
        catch (FormulaException ex)
        {
            _errors[source.Path] = ex;
            return _compiled[source.Path] = null;
        }
        finally
        {
            _compiling.Remove(source.Path);
        }
    }

    private Node? Find(IReadOnlyList<string> path)
    {
        if (path.Count == 0 || _depth > MaxDepth)
        {
            return null;
        }

        if (_spec.Types.TryGetValue(FormulaCompiler.ItemPath(path), out var given))
        {
            return new Node(given);
        }

        _depth++;
        try
        {
            for (var i = path.Count; i >= 1; i--)
            {
                if (_sources.TryGetValue(FormulaCompiler.ItemPath(path.Take(i)), out var source))
                {
                    return Start(source) is { } start ? Walk(start, path.Skip(i).ToList()) : null;
                }
            }

            return null;
        }
        finally
        {
            _depth--;
        }
    }

    private Node? Start(DataSourceSpec d) => d.Kind switch
    {
        DataSourceKind.Container => new Node(ErType.Record),
        DataSourceKind.Object => new Node(ErType.Record, Class: d.Value, Rdp: d.Rdp),
        DataSourceKind.Class => new Node(ErType.Record, Class: d.Value),
        DataSourceKind.Table => new Node(ErType.Record, StaticTable: d.Value),
        DataSourceKind.TableRecords => new Node(ErType.RecordList, Table: d.Value),
        DataSourceKind.Enum => new Node(ErType.Record, EnumSource: d.Value),
        // A group-by is a list of groups; each group has grouped, aggregated and lines.
        DataSourceKind.GroupBy => new Node(ErType.RecordList, Group: d),
        DataSourceKind.Formula => TryCompile(d) is { } c ? new Node(c.ResultType, Alias: c.Source) : null,
        _ => null,
    };

    private Node? Walk(Node node, IReadOnlyList<string> rest)
    {
        for (var i = 0; i < rest.Count; i++)
        {
            if (node.Alias is { } alias)
            {
                // A calculated field: the rest of the path goes on from the path its formula gives.
                return Find([.. alias, .. rest.Skip(i)]);
            }

            if (Step(node, rest[i]) is not { } next)
            {
                return null;
            }

            node = next;
        }

        return node;
    }

    private Node? Step(Node node, string name)
    {
        var method = name.EndsWith("()", StringComparison.Ordinal) ? name[..^2] : null;
        if (node.Group is { } group)
        {
            return GroupStep(group, node.GroupPart, name);
        }

        if (node.EnumSource is not null)
        {
            return method is null ? new Node(ErType.Enum) : null;
        }

        if (node.RelationsOf is { } of)
        {
            return _aot?.Table(of) is { } t && t.Relations.TryGetValue(name, out var related) ? new Node(ErType.Record, Table: related) : null;
        }

        if (node.Table is { } tableName)
        {
            if (name == ">Relations")
            {
                return new Node(ErType.Record, RelationsOf: tableName);
            }

            var table = _aot?.Table(tableName);
            if (table is null)
            {
                return null;
            }

            var member = method is not null
                ? table.Methods.GetValueOrDefault(method)
                : table.Fields.GetValueOrDefault(name) ?? table.Methods.GetValueOrDefault(name);
            return member is null ? null : FromMember(member, rdp: false);
        }

        if (node.StaticTable is { } staticTable)
        {
            // ER's "Table" data source gives the table's (static) methods.
            return _aot?.Table(staticTable)?.Methods.GetValueOrDefault(method ?? name) is { } member ? FromMember(member, rdp: false) : null;
        }

        if (node.Class is { } className)
        {
            return _aot?.Class(className)?.Methods.GetValueOrDefault(method ?? name) is { } member
                ? FromMember(member, node.Rdp && method is null)
                : null;
        }

        return null;
    }

    private static Node FromMember(AotMember member, bool rdp) =>
        rdp && member.Type == ErType.Record && member.Table is not null
            ? new Node(ErType.RecordList, Table: member.Table)
            : new Node(member.Type, Table: member.Table, Class: member.Class);

    private Node? GroupStep(DataSourceSpec group, string? part, string name)
    {
        var list = Split(group.Value!);
        switch (part)
        {
            case null when name.Equals("lines", StringComparison.OrdinalIgnoreCase):
                return new Node(ErType.RecordList, Alias: list);
            case null when name.Equals("grouped", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("aggregated", StringComparison.OrdinalIgnoreCase):
                return new Node(ErType.Record, Group: group, GroupPart: name.ToLowerInvariant());
            case "grouped":
                var field = group.GroupFields!.FirstOrDefault(f => Split(f)[^1].Equals(name, StringComparison.OrdinalIgnoreCase));
                return field is null ? null : Find([.. list, .. Split(field)]);
            case "aggregated":
                var a = group.Aggregations!.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                return a is null ? null
                    : a.Function == "count" ? new Node(ErType.Integer)
                    : Find([.. list, .. Split(a.Field)]) is { } f ? new Node(f.Type) : null;
            default:
                return null;
        }
    }
}
