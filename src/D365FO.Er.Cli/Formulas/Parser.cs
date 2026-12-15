namespace D365FO.Er.Cli.Formulas;

/// <summary>
/// Reads formula text into a <see cref="SyntaxNode"/> tree. Precedence, lowest first:
/// comparisons (= &lt;&gt; &lt; &lt;= &gt; &gt;=), then + - &amp;, then * /, then signs.
/// Operators of one level group from the left.
/// </summary>
public sealed class Parser
{
    private readonly List<Token> _tokens;
    private int _next;

    private Parser(string text) => _tokens = Lexer.Tokenize(text);

    public static SyntaxNode Parse(string text)
    {
        var parser = new Parser(text);
        var node = parser.Comparison();
        var end = parser.Peek;
        return end.Kind == TokenKind.End
            ? node
            : throw new FormulaException("SYNTAX_ERROR", $"Unexpected '{end.Text}' at position {end.Position}.", end.Position);
    }

    private Token Peek => _tokens[_next];

    private Token Take() => _tokens[_next++];

    private bool IsOperator(params string[] ops) => Peek.Kind == TokenKind.Operator && ops.Contains(Peek.Text);

    private void Expect(string op)
    {
        if (!IsOperator(op))
        {
            var t = Peek;
            throw new FormulaException("SYNTAX_ERROR",
                $"Expected '{op}' at position {t.Position}, found {(t.Kind == TokenKind.End ? "the end" : $"'{t.Text}'")}.", t.Position);
        }

        _next++;
    }

    private SyntaxNode Comparison()
    {
        var left = Additive();
        while (IsOperator("=", "<>", "<", "<=", ">", ">="))
        {
            var op = Take();
            left = new BinaryExpression(op.Text, left, Additive(), op.Position);
        }

        return left;
    }

    private SyntaxNode Additive()
    {
        var left = Multiplicative();
        while (IsOperator("+", "-", "&"))
        {
            var op = Take();
            left = new BinaryExpression(op.Text, left, Multiplicative(), op.Position);
        }

        return left;
    }

    private SyntaxNode Multiplicative()
    {
        var left = Unary();
        while (IsOperator("*", "/"))
        {
            var op = Take();
            left = new BinaryExpression(op.Text, left, Unary(), op.Position);
        }

        return left;
    }

    private SyntaxNode Unary()
    {
        if (IsOperator("-", "+"))
        {
            var op = Take();
            return new UnaryExpression(op.Text, Unary(), op.Position);
        }

        return Postfix(Primary());
    }

    /// <summary>A path after a call or parentheses: FIRSTORNULL(x).Name.</summary>
    private SyntaxNode Postfix(SyntaxNode node)
    {
        if (node is PathExpression || !IsOperator("."))
        {
            return node;
        }

        var position = Peek.Position;
        var steps = new List<PathStep>();
        while (IsOperator("."))
        {
            _next++;
            steps.Add(Step());
        }

        return new MemberAccess(node, steps, position);
    }

    private SyntaxNode Primary()
    {
        var t = Peek;
        switch (t.Kind)
        {
            case TokenKind.String:
                _next++;
                return new StringLiteral(t.Text, t.Position);
            case TokenKind.Label:
                _next++;
                return new LabelLiteral(t.Text, t.Position);
            case TokenKind.Number:
                _next++;
                return new NumberLiteral(t.Text, !t.Text.Contains('.'), t.Position);
            case TokenKind.Operator when t.Text == "(":
                _next++;
                var inner = Comparison();
                Expect(")");
                return new ParenExpression(inner, t.Position);
            case TokenKind.Name when t.Text != "@" && _tokens[_next + 1] is { Kind: TokenKind.Operator, Text: "(" }:
                _next += 2;
                return new FunctionCall(t.Text, Arguments(), t.Position);
            case TokenKind.Name when t.Text.Equals("true", StringComparison.OrdinalIgnoreCase)
                                     || t.Text.Equals("false", StringComparison.OrdinalIgnoreCase):
                _next++;
                return new BooleanLiteral(t.Text.Equals("true", StringComparison.OrdinalIgnoreCase), t.Position);
            case TokenKind.Name or TokenKind.QuotedName:
                var steps = new List<PathStep> { Step() };
                while (IsOperator("."))
                {
                    _next++;
                    steps.Add(Step());
                }

                return new PathExpression(steps, t.Position);
            default:
                throw new FormulaException("SYNTAX_ERROR",
                    t.Kind == TokenKind.End ? "The formula ends too early." : $"Unexpected '{t.Text}' at position {t.Position}.", t.Position);
        }
    }

    private PathStep Step()
    {
        var t = Take();
        // An enum value name can start with a digit: Enums.VariantEnum.003.
        if (t.Kind is not (TokenKind.Name or TokenKind.QuotedName or TokenKind.Number))
        {
            throw new FormulaException("SYNTAX_ERROR", $"Expected a name at position {t.Position}.", t.Position);
        }

        if (IsOperator("("))
        {
            _next++;
            return new PathStep(t.Text, false, Arguments(), t.Position);
        }

        return new PathStep(t.Text, t.Kind == TokenKind.QuotedName, null, t.Position);
    }

    /// <summary>Reads arguments after '(' up to and including ')'. ER also accepts ';' between arguments.</summary>
    private List<SyntaxNode> Arguments()
    {
        var arguments = new List<SyntaxNode>();
        if (IsOperator(")"))
        {
            _next++;
            return arguments;
        }

        while (true)
        {
            arguments.Add(Comparison());
            if (IsOperator(",", ";"))
            {
                _next++;
                continue;
            }

            Expect(")");
            return arguments;
        }
    }
}
