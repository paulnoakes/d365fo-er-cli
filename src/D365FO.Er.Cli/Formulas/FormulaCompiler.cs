using System.Globalization;
using System.Xml.Linq;

namespace D365FO.Er.Cli.Formulas;

/// <summary>A compiled formula: the root node (the child of &lt;Expression&gt;) and its type.</summary>
/// <param name="Known">The type of the result when <paramref name="Type"/> is Any or Numeric and the compiler can tell it, else Any.</param>
/// <param name="Source">The data source path that a list or record result comes from (FIRSTORNULL(list) → list), or null.</param>
public sealed record CompiledFormula(string Text, XElement Node, ErType Type, ErType Known = ErType.Any, IReadOnlyList<string>? Source = null)
{
    /// <summary>The best type the compiler knows for the result.</summary>
    public ErType ResultType => Type is ErType.Any or ErType.Numeric && Known != ErType.Any ? Known : Type;

    /// <summary>The &lt;Expression&gt; element that holds the tree.</summary>
    public XElement Expression() => new("Expression", new XElement(Node));
}

/// <summary>
/// Compiles formula text into ER's typed expression tree: the nodes that ER stores in
/// &lt;Expression&gt; next to ExpressionAsString. Paths get their types from an
/// <see cref="ITypeResolver"/>; functions and operators get theirs from
/// <see cref="Functions"/> and the rules below. Where a slot needs a type and the value's
/// type is known only at run time (IF, CASE, a method call), the value is wrapped in an
/// adapter node of that type, as ER does.
/// </summary>
/// <param name="resolver">Gives the types of data source paths.</param>
/// <param name="currentPath">
/// What '@' stands for: the path of the data source that holds the formula's calculated
/// field ('@.'$TaxBase' in a field of $RRG/$section456 is $RRG/$section456/$TaxBase).
/// </param>
public sealed class FormulaCompiler(ITypeResolver resolver, IReadOnlyList<string>? currentPath = null)
{
    private const string Prefix = "ERExpression";

    /// <summary>
    /// A compiled value. Type is the type of the node: Any for a node whose type ER decides at
    /// run time (IF, CASE, a method call, a field of a function's result), Numeric for + - *.
    /// Known is the real type of an Any value when the compiler can tell it, or of a Numeric
    /// value (Integer, Int64 or Real); an adapter around the value has this type. Source is
    /// the data source path of a list or record, so that a field of FIRSTORNULL(list) can be
    /// typed.
    /// </summary>
    private sealed record Bound(XElement Node, ErType Type, ErType Known = ErType.Any, IReadOnlyList<string>? Source = null);

    /// <summary>A path as ER writes it in ItemPath: names joined by '/', a '/' in a name written as '\/'.</summary>
    public static string ItemPath(IEnumerable<string> names) => string.Join('/', names.Select(n => n.Replace("/", "\\/")));

    /// <summary>Splits an ItemPath ('a/b\/c') into names ('a', 'b/c').</summary>
    public static List<string> SplitItemPath(string path)
    {
        var names = new List<string>();
        var current = new System.Text.StringBuilder();
        for (var i = 0; i < path.Length; i++)
        {
            if (path[i] == '\\' && i + 1 < path.Length && path[i + 1] == '/')
            {
                current.Append('/');
                i++;
            }
            else if (path[i] == '/')
            {
                names.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(path[i]);
            }
        }

        names.Add(current.ToString());
        return names;
    }

    /// <summary>Compiles a formula.</summary>
    /// <param name="target">
    /// The type that the formula's result goes to (a model field, a format element). The root
    /// gets an adapter when its type is known only at run time, and a whole number constant
    /// becomes a real constant for a Real target. Null leaves the root as it is.
    /// </param>
    public CompiledFormula Compile(string text, SlotType? target = null)
    {
        var bound = Bind(Parser.Parse(text));
        if (target is { } slot)
        {
            if (slot == SlotType.Real && bound.Node.Name.LocalName == Prefix + "IntConstant")
            {
                bound = ToReal(bound);
            }
            else if (slot != SlotType.Numeric && bound.Type is ErType.Any or ErType.Numeric)
            {
                bound = new Bound(Coerce(bound, slot, 0), SlotTypes[slot].Type);
            }
        }

        return new CompiledFormula(text, bound.Node, bound.Type, bound.Known, bound.Source);
    }

    private static XElement Node(string name, params object?[] content) => new(Prefix + name, content);

    private static XElement SlotElement(string name, XElement value) => new(name, value);

    /// <summary>Writes a node with its slots in the order ER writes them: by slot name.</summary>
    private static XElement WithSlots(string name, IEnumerable<(string Slot, XElement Value)> slots) =>
        Node(name, slots.OrderBy(s => s.Slot, StringComparer.Ordinal).Select(s => SlotElement(s.Slot, s.Value)).ToArray<object>());

    private Bound Bind(SyntaxNode node) => node switch
    {
        StringLiteral s => new Bound(Node("StringConstant", Value(s.Value)), ErType.String),
        BooleanLiteral b => new Bound(Node("BooleanConstant", b.Value ? new XAttribute("Value", "1") : null!), ErType.Boolean),
        NumberLiteral n => Number(n),
        LabelLiteral l => new Bound(Node("StringLabel", SlotElement("LabelId", Node("StringConstant", Value(l.Id)))), ErType.String),
        ParenExpression p => Bind(p.Inner),
        PathExpression p => Path(p.Steps, p.Position),
        MemberAccess m => Relative(m),
        FunctionCall f => Call(f),
        UnaryExpression u => Unary(u),
        BinaryExpression b => Binary(b),
        _ => throw new FormulaException("SYNTAX_ERROR", $"Cannot compile '{node.GetType().Name}'.", node.Position),
    };

    private static Bound ToReal(Bound integerConstant) => new(Node("RealConstant", integerConstant.Node.Attribute("Value")), ErType.Real);

    private static XAttribute? Value(string value) => value.Length == 0 ? null : new XAttribute("Value", value);

    private static Bound Number(NumberLiteral n)
    {
        if (n.IsInteger)
        {
            var value = long.Parse(n.Text, CultureInfo.InvariantCulture);
            var text = value == 0 ? null : new XAttribute("Value", value.ToString(CultureInfo.InvariantCulture));
            return value is >= int.MinValue and <= int.MaxValue
                ? new Bound(Node("IntConstant", text!), ErType.Integer)
                : new Bound(Node("Int64Constant", text!), ErType.Int64);
        }

        var real = decimal.Parse(n.Text.TrimEnd('.'), CultureInfo.InvariantCulture);
        return new Bound(Node("RealConstant", real == 0 ? null! : new XAttribute("Value", real.ToString("G29", CultureInfo.InvariantCulture))), ErType.Real);
    }

    // ---- Paths ----

    private static readonly Dictionary<ErType, string> ItemValueNodes = new()
    {
        [ErType.Boolean] = "BooleanItemValue", [ErType.Guid] = "GuidItemValue", [ErType.Int64] = "Int64ItemValue",
        [ErType.Integer] = "IntItemValue", [ErType.Real] = "RealItemValue", [ErType.String] = "StringItemValue",
        [ErType.Date] = "DateItemValue", [ErType.Time] = "TimeItemValue", [ErType.Enum] = "EnumItemValue",
        [ErType.Record] = "DataContainerItemValue", [ErType.RecordList] = "ListItemValue",
        [ErType.Container] = "ContainerItemValue", [ErType.DateTime] = "DateTimeItemValue",
    };

    private Bound Path(IReadOnlyList<PathStep> steps, int position)
    {
        var names = steps.Select(s => s.Name).ToList();
        if (names[0] == "@")
        {
            if (currentPath is null)
            {
                throw new FormulaException("UNKNOWN_PATH", "'@' is used, but the formula is not in a calculated field.", position);
            }

            names = [.. currentPath, .. names.Skip(1)];
        }

        var lastCall = steps.ToList().FindLastIndex(s => s.Arguments is not null);
        if (lastCall >= 0)
        {
            // A method with arguments: a generic call; the steps after it are a relative path.
            var callPath = names.Take(lastCall + 1).ToList();
            var call = Node("GenericCall", new XAttribute("ItemPath", ItemPath(callPath)));
            var arguments = steps[lastCall].Arguments!;
            if (arguments.Count > 0)
            {
                call.Add(new XElement("Contents.", arguments.Select(a => Bind(a).Node)));
            }

            var bound = new Bound(call, ErType.Any, resolver.ResolveCall(callPath) ?? ErType.Any);
            return lastCall == steps.Count - 1 ? bound : RelativeNode(bound, names.Skip(lastCall + 1).ToList(), position);
        }

        var type = resolver.Resolve(names)
            ?? throw new FormulaException("UNKNOWN_PATH", $"'{string.Join('.', names)}' is not a data source path.", position);
        if (!ItemValueNodes.TryGetValue(type, out var nodeName))
        {
            throw new FormulaException("UNKNOWN_PATH", $"'{string.Join('.', names)}' has type {type}, which a formula cannot use.", position);
        }

        return new Bound(Node(nodeName, new XAttribute("ItemPath", ItemPath(names))), type, type, names);
    }

    private Bound Relative(MemberAccess m)
    {
        if (m.Steps.Any(s => s.Arguments is not null))
        {
            throw new FormulaException("NOT_SUPPORTED", "A method call after a function result is not supported yet.", m.Position);
        }

        return RelativeNode(Bind(m.Target), m.Steps.Select(s => s.Name).ToList(), m.Position);
    }

    /// <summary>A field of a record that a function or a call gives: its type is known when the record's source path is.</summary>
    private Bound RelativeNode(Bound container, IReadOnlyList<string> names, int position)
    {
        IReadOnlyList<string>? source = container.Source is null ? null : [.. container.Source, .. names];
        var known = source is null ? ErType.Any : resolver.Resolve(source) ?? ErType.Any;
        return new Bound(Node("GenericRelativeItemValue", new XAttribute("RelativePath", ItemPath(names)),
            SlotElement("DataContainer", Coerce(container, SlotType.Record, position))), ErType.Any, known, source);
    }

    // ---- Functions ----

    private Bound Call(FunctionCall f)
    {
        var forms = Functions.Forms(f.Name).ToList();
        if (forms.Count == 0)
        {
            throw new FormulaException("UNKNOWN_FUNCTION", $"'{f.Name}' is not an ER function that the compiler knows.", f.Position);
        }

        var arguments = f.Arguments.Select(Bind).ToList();
        FormulaException? last = null;
        foreach (var form in forms.Where(fm => fm.Variadic || fm.Slots.Count == arguments.Count))
        {
            try
            {
                return Apply(form, arguments, f.Position);
            }
            catch (FormulaException ex) when (ex.Code == "TYPE_MISMATCH")
            {
                last = ex;
            }
        }

        throw last ?? new FormulaException("WRONG_ARGUMENTS",
            $"{f.Name.ToUpperInvariant()} does not take {arguments.Count} arguments. Forms: "
            + string.Join("; ", forms.Select(fm => $"{fm.Name}({(fm.Variadic ? "..." : string.Join(", ", fm.Slots.Select(s => s.Name)))})")) + ".",
            f.Position);
    }

    /// <summary>Functions whose result is the records of their first argument (a list or a record of it).</summary>
    private static readonly HashSet<string> KeepsSource = new(StringComparer.OrdinalIgnoreCase)
        { "FIRSTORNULL", "FIRST", "FILTER", "WHERE", "ORDERBY", "REVERSE", "INDEX", "LISTOFFIRSTITEM", "ALLITEMS", "ALLITEMSQUERY" };

    private static Bound Apply(FunctionForm form, IReadOnlyList<Bound> arguments, int position)
    {
        var source = KeepsSource.Contains(form.Name) && arguments.Count > 0 ? arguments[0].Source : null;
        if (form.Variadic)
        {
            var items = arguments.Select(a => Coerce(a, form.ListType!.Value, position)).ToList();
            var known = form.Name.Equals("CASE", StringComparison.OrdinalIgnoreCase)
                ? Common(arguments.Where((_, i) => i > 0 && (i % 2 == 0 || i == arguments.Count - 1)).ToList())
                : form.Result;
            return new Bound(Node(form.Node, items.Count == 0 ? null : new XElement("Contents.", items)), form.Result, known, source);
        }

        var values = arguments.ToList();
        if (form.Node == "GenericIf")
        {
            // A whole number constant next to a real value becomes a real constant: IF(c, x.Amount, 0).
            if (IsIntConstant(values[2]) && Typed(values[1]) == ErType.Real) values[2] = ToReal(values[2]);
            if (IsIntConstant(values[1]) && Typed(values[2]) == ErType.Real) values[1] = ToReal(values[1]);
        }

        var slots = form.Slots.Select((slot, i) => (slot.Name, Coerce(values[i], slot.Type, position))).ToList();
        var result = form.Node == "GenericIf" ? Common([values[1], values[2]]) : form.Result;
        return new Bound(WithSlots(form.Node, slots), form.Result, result, source);
    }

    private static bool IsIntConstant(Bound b) => b.Node.Name.LocalName == Prefix + "IntConstant";

    /// <summary>The type a value really has: its node type, or its known type for a run-time value.</summary>
    private static ErType Typed(Bound b) => b.Type is ErType.Any or ErType.Numeric ? b.Known : b.Type;

    /// <summary>The type of IF and CASE results: the first one that is known.</summary>
    private static ErType Common(IReadOnlyList<Bound> results) =>
        results.Select(Typed).FirstOrDefault(t => t is not ErType.Any) is var t && t != default ? t : ErType.Any;

    // ---- Operators ----

    private static bool IsNumber(ErType t) => t is ErType.Integer or ErType.Int64 or ErType.Real or ErType.Numeric;

    /// <summary>The kind of a number: Real wins over Int64, Int64 over Integer; a value of unknown type counts as Real.</summary>
    private static ErType Kind(Bound b) => Typed(b) is ErType.Integer or ErType.Int64 ? Typed(b) : ErType.Real;

    private static ErType Widest(ErType a, ErType b) =>
        a == ErType.Real || b == ErType.Real ? ErType.Real : a == ErType.Int64 || b == ErType.Int64 ? ErType.Int64 : ErType.Integer;

    private Bound Unary(UnaryExpression u)
    {
        var operand = Bind(u.Operand);
        var name = u.Operator == "-" ? "NumericUnarySubtract" : "NumericUnaryAdd";
        return new Bound(Node(name, SlotElement("Expression", Coerce(operand, SlotType.Numeric, u.Position))), ErType.Numeric, Kind(operand));
    }

    private Bound Binary(BinaryExpression b)
    {
        var left = Bind(b.Left);
        var right = Bind(b.Right);
        switch (b.Operator)
        {
            case "&":
                return new Bound(Node("StringConcatenate", new XElement("Contents.",
                    Coerce(left, SlotType.String, b.Position), Coerce(right, SlotType.String, b.Position))), ErType.String);
            case "+" when left.Type == ErType.Date && IsNumber(right.Type):
                return new Bound(WithSlots("DateAddDays", [("DateExpression", left.Node), ("Days", Coerce(right, SlotType.Integer, b.Position))]), ErType.Date);
            case "+" when right.Type == ErType.Date && IsNumber(left.Type):
                return new Bound(WithSlots("DateAddDaysTo", [("DateExpression", right.Node), ("Days", Coerce(left, SlotType.Integer, b.Position))]), ErType.Date);
            case "+" or "-" or "*" or "/":
                // In +, a whole number constant before a real value becomes a real constant
                // (0 + x.Amount). After it, and in - * /, it stays whole (x.Amount + 1, 100 - x.Pct).
                if (b.Operator == "+" && IsIntConstant(left) && Typed(right) == ErType.Real)
                {
                    left = ToReal(left);
                }

                var (name, first, second) = b.Operator switch
                {
                    "+" => ("NumericAdd", "FirstAddend", "SecondAddend"),
                    "-" => ("NumericSubtract", "Minuend", "Subtraend"),
                    "*" => ("NumericMultiply", "Multiplicand", "Multiplier"),
                    _ => ("NumericDivide", "Dividend", "Divisor"),
                };
                var operands = WithSlots(name, [(first, Coerce(left, SlotType.Numeric, b.Position)), (second, Coerce(right, SlotType.Numeric, b.Position))]);
                // Division is a Real node; + - * are Numeric, of the widest kind of their operands.
                return b.Operator == "/"
                    ? new Bound(operands, ErType.Real, ErType.Real)
                    : new Bound(operands, ErType.Numeric, Widest(Kind(left), Kind(right)));
            default:
                return Comparison(b, left, right);
        }
    }

    private static Bound Comparison(BinaryExpression b, Bound left, Bound right)
    {
        var type = Typed(left) is ErType.Any ? Typed(right) : Typed(left);
        if (type == ErType.Numeric) type = Kind(left);
        var (family, slot) = type switch
        {
            ErType.String => ("String", SlotType.String),
            ErType.Enum => ("Enum", SlotType.Enum),
            ErType.Date => ("Date", SlotType.Date),
            ErType.DateTime => ("DateTime", SlotType.DateTime),
            ErType.Boolean => ("Boolean", SlotType.Boolean),
            ErType.Guid => ("Guid", SlotType.Guid),
            _ when IsNumber(type) => ("Numeric", NumberSlot(Typed(left) is ErType.Any ? right : left)),
            _ => throw new FormulaException("CANNOT_COMPARE", $"Cannot compare values of type {left.Type} and {right.Type}.", b.Position),
        };

        var name = (b.Operator, family) switch
        {
            ("=", _) => family + "Equals",
            ("<>", _) => family + "NotEquals",
            (">", _) => family + "Greater",
            (">=", _) => family + "GreaterOrEqual",
            ("<", "String" or "Numeric") => family + "Lesser",
            ("<=", "String" or "Numeric") => family + "LesserOrEqual",
            ("<", _) => family + "Less",
            ("<=", "Date") => "DateLessrOrEqual",
            ("<=", _) => family + "LessOrEqual",
            _ => throw new FormulaException("SYNTAX_ERROR", $"Unknown operator '{b.Operator}'.", b.Position),
        };

        return new Bound(WithSlots(name, [("FirstExpression", Coerce(left, slot, b.Position)), ("SecondExpression", Coerce(right, slot, b.Position))]), ErType.Boolean);
    }

    /// <summary>The slot for the other side of a number comparison: a run-time value gets an adapter of this side's kind.</summary>
    /// <remarks>A constant does not count: ER types a run-time value next to 0 as Real.</remarks>
    private static SlotType NumberSlot(Bound typed) => IsConstant(typed) ? SlotType.Numeric : Kind(typed) switch
    {
        ErType.Integer => SlotType.IntegerOrNumber,
        ErType.Int64 => SlotType.Int64OrNumber,
        _ => SlotType.Numeric,
    };

    private static bool IsConstant(Bound b) => b.Node.Name.LocalName is Prefix + "IntConstant" or Prefix + "Int64Constant" or Prefix + "RealConstant";

    // ---- Types ----

    private static readonly Dictionary<SlotType, (ErType Type, string Adapter)> SlotTypes = new()
    {
        [SlotType.Boolean] = (ErType.Boolean, "BooleanAdapter"), [SlotType.String] = (ErType.String, "StringAdapter"),
        [SlotType.Real] = (ErType.Real, "RealAdapter"), [SlotType.Integer] = (ErType.Integer, "IntAdapter"),
        [SlotType.Int64] = (ErType.Int64, "Int64Adapter"), [SlotType.Date] = (ErType.Date, "DateAdapter"),
        [SlotType.DateTime] = (ErType.DateTime, "DateTimeAdapter"), [SlotType.Enum] = (ErType.Enum, "EnumAdapter"),
        [SlotType.Guid] = (ErType.Guid, "GuidAdapter"), [SlotType.Record] = (ErType.Record, "DataContainerAdapter"),
        [SlotType.List] = (ErType.RecordList, "ListAdapter"), [SlotType.Container] = (ErType.Container, "ContainerAdapter"),
    };

    /// <summary>
    /// The value for a slot: as it is when its type fits, in an adapter when its type is known
    /// only at run time. A number fits any number slot.
    /// </summary>
    private static XElement Coerce(Bound value, SlotType slot, int position)
    {
        if (slot == SlotType.Any)
        {
            return value.Node;
        }

        if (slot is SlotType.Numeric or SlotType.IntegerOrNumber or SlotType.Int64OrNumber)
        {
            // Any number as it is; a run-time value in an adapter of the number kind.
            var adapter = IsNumber(value.Known) ? AdapterFor(value.Known)
                : slot switch { SlotType.IntegerOrNumber => "IntAdapter", SlotType.Int64OrNumber => "Int64Adapter", _ => "RealAdapter" };
            return IsNumber(value.Type) ? value.Node
                : value.Type == ErType.Any ? Node(adapter, SlotElement("Expression", value.Node))
                : throw Mismatch(value, slot, position);
        }

        var (type, typeAdapter) = SlotTypes[slot];
        if (value.Type == type || (IsNumber(type) && value.Type is ErType.Integer or ErType.Int64 or ErType.Real))
        {
            return value.Node;
        }

        if (value.Type == ErType.Numeric && IsNumber(type))
        {
            // The result of + - * gets an adapter of its own kind: COUNT(x) + 1 → IntAdapter.
            return Node(AdapterFor(value.Known), SlotElement("Expression", value.Node));
        }

        if (value.Type != ErType.Any)
        {
            throw Mismatch(value, slot, position);
        }

        // A run-time value gets an adapter of its real type when known, else of the slot's type.
        var known = value.Known;
        var fits = known == type || IsNumber(known) && IsNumber(type);
        return Node(fits ? AdapterFor(known) : typeAdapter, SlotElement("Expression", value.Node));
    }

    private static string AdapterFor(ErType type) => type switch
    {
        ErType.Integer => "IntAdapter",
        ErType.Int64 => "Int64Adapter",
        ErType.RecordList => "ListAdapter",
        ErType.Record => "DataContainerAdapter",
        _ => SlotTypes.Values.First(v => v.Type == type).Adapter,
    };

    private static FormulaException Mismatch(Bound value, SlotType slot, int position) =>
        new("TYPE_MISMATCH", $"A {value.Type} value is used where {slot} is needed.", position);
}
