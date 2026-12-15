namespace D365FO.Er.Cli.Formulas;

/// <summary>
/// The type of a value in a formula. The numbers are the LFDataItemType codes that data
/// models use (docs/er-xml/enums.md), so a model field's Type maps straight to it.
/// </summary>
public enum ErType
{
    Void = 0,
    Boolean = 1,
    Guid = 2,
    Int64 = 3,
    Integer = 4,
    Real = 5,
    String = 6,
    Date = 7,
    Time = 8,
    Enum = 9,
    Record = 10,
    RecordList = 11,
    Container = 13,
    DateTime = 14,

    /// <summary>Not known until run time: IF, CASE, a method call, a field of a call's result.</summary>
    Any = 100,

    /// <summary>A number whose kind is known only at run time: the result of + - * and a sign.</summary>
    Numeric = 101,
}

/// <summary>Gives the type of a data source path, such as ["model", "Lines", "Amount"].</summary>
public interface ITypeResolver
{
    /// <summary>The type of the item at the path, or null when there is no such item.</summary>
    ErType? Resolve(IReadOnlyList<string> path);

    /// <summary>The type that a method call returns (path ends with the method name), or null when not known.</summary>
    ErType? ResolveCall(IReadOnlyList<string> path) => null;
}

/// <summary>A resolver over a fixed dictionary of paths ('/'-separated). For tests and for the oracle.</summary>
public sealed class DictionaryTypeResolver(IReadOnlyDictionary<string, ErType> types, IReadOnlyDictionary<string, ErType>? calls = null) : ITypeResolver
{
    public ErType? Resolve(IReadOnlyList<string> path) =>
        types.TryGetValue(FormulaCompiler.ItemPath(path), out var type) ? type : null;

    public ErType? ResolveCall(IReadOnlyList<string> path) =>
        calls is not null && calls.TryGetValue(FormulaCompiler.ItemPath(path), out var type) ? type : null;
}
