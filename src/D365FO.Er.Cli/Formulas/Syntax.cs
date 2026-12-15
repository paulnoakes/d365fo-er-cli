namespace D365FO.Er.Cli.Formulas;

/// <summary>A formula that cannot be read or compiled. Position is the 0-based index in the text.</summary>
public sealed class FormulaException(string code, string message, int position = -1) : Exception(message)
{
    public string Code { get; } = code;

    public int Position { get; } = position;
}

/// <summary>The syntax tree of a formula, before types are known.</summary>
public abstract record SyntaxNode(int Position);

/// <summary>A text constant: "abc". Value is without quotes.</summary>
public sealed record StringLiteral(string Value, int Position) : SyntaxNode(Position);

/// <summary>A number constant. Text is as written; IsInteger is false when it has a decimal point.</summary>
public sealed record NumberLiteral(string Text, bool IsInteger, int Position) : SyntaxNode(Position);

/// <summary>true or false.</summary>
public sealed record BooleanLiteral(bool Value, int Position) : SyntaxNode(Position);

/// <summary>A label: @"GER_LABEL:Id" or @"SYS123". Id is without quotes.</summary>
public sealed record LabelLiteral(string Id, int Position) : SyntaxNode(Position);

/// <summary>One step of a path: a name, or a method call when Arguments is not null.</summary>
public sealed record PathStep(string Name, bool Quoted, IReadOnlyList<SyntaxNode>? Arguments, int Position);

/// <summary>A path from a data source: model.Lines.Amount, 'Tables'.CustTable.'find()'.</summary>
public sealed record PathExpression(IReadOnlyList<PathStep> Steps, int Position) : SyntaxNode(Position);

/// <summary>A function call: IF(a, b, c).</summary>
public sealed record FunctionCall(string Name, IReadOnlyList<SyntaxNode> Arguments, int Position) : SyntaxNode(Position);

/// <summary>A path after another expression: FIRSTORNULL(x).Name.</summary>
public sealed record MemberAccess(SyntaxNode Target, IReadOnlyList<PathStep> Steps, int Position) : SyntaxNode(Position);

/// <summary>An operator with two operands: + - * / &amp; = &lt;&gt; &lt; &lt;= &gt; &gt;=.</summary>
public sealed record BinaryExpression(string Operator, SyntaxNode Left, SyntaxNode Right, int Position) : SyntaxNode(Position);

/// <summary>A sign: -x or +x.</summary>
public sealed record UnaryExpression(string Operator, SyntaxNode Operand, int Position) : SyntaxNode(Position);

/// <summary>An expression in parentheses. Kept, because ER keeps a parenthesized operation as written.</summary>
public sealed record ParenExpression(SyntaxNode Inner, int Position) : SyntaxNode(Position);
