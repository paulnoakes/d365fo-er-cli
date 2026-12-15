using System.Text;

namespace D365FO.Er.Cli.Formulas;

public enum TokenKind { Name, QuotedName, String, Number, Label, Operator, End }

public readonly record struct Token(TokenKind Kind, string Text, int Position);

/// <summary>
/// Splits formula text into tokens. Text constants use double quotes ("" for a quote inside),
/// names that are not plain identifiers use single quotes ('' for a quote inside), labels are
/// @"Id".
/// </summary>
public static class Lexer
{
    private static readonly string[] Operators = ["<>", "<=", ">=", "+", "-", "*", "/", "&", "=", "<", ">", "(", ")", ",", ".", ";"];

    public static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            var start = i;
            if (c == '"')
            {
                tokens.Add(new Token(TokenKind.String, Quoted(text, ref i, '"'), start));
            }
            else if (c == '\'')
            {
                tokens.Add(new Token(TokenKind.QuotedName, Quoted(text, ref i, '\''), start));
            }
            else if (c == '@' && i + 1 < text.Length && text[i + 1] == '"')
            {
                i++;
                tokens.Add(new Token(TokenKind.Label, Quoted(text, ref i, '"'), start));
            }
            else if (char.IsDigit(c))
            {
                while (i < text.Length && char.IsDigit(text[i])) i++;
                // "3.5" and "3." are real numbers; "3.Name" is not a number with a decimal point.
                if (i < text.Length && text[i] == '.' && (i + 1 >= text.Length || !IsNameStart(text[i + 1]) && text[i + 1] != '\''))
                {
                    i++;
                    while (i < text.Length && char.IsDigit(text[i])) i++;
                }

                tokens.Add(new Token(TokenKind.Number, text[start..i], start));
            }
            else if (c == '@')
            {
                // '@' alone is a name: the current item in some data sources ('@.'$TaxBase').
                i++;
                tokens.Add(new Token(TokenKind.Name, "@", start));
            }
            else if (IsNameStart(c))
            {
                while (i < text.Length && IsNamePart(text[i])) i++;
                tokens.Add(new Token(TokenKind.Name, text[start..i], start));
            }
            else
            {
                var op = Operators.FirstOrDefault(o => string.CompareOrdinal(text, i, o, 0, o.Length) == 0)
                    ?? throw new FormulaException("SYNTAX_ERROR", $"Unexpected character '{c}' at position {i}.", i);
                i += op.Length;
                tokens.Add(new Token(TokenKind.Operator, op, start));
            }
        }

        tokens.Add(new Token(TokenKind.End, "", text.Length));
        return tokens;
    }

    private static bool IsNameStart(char c) => char.IsLetter(c) || c is '_' or '$' or '#';

    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '#';

    /// <summary>Reads a quoted run that starts at text[i]; a doubled quote stands for one quote.</summary>
    private static string Quoted(string text, ref int i, char quote)
    {
        var start = i;
        var value = new StringBuilder();
        i++;
        while (true)
        {
            if (i >= text.Length)
            {
                throw new FormulaException("SYNTAX_ERROR", $"The quoted text that starts at position {start} has no closing {quote}.", start);
            }

            if (text[i] == quote)
            {
                if (i + 1 < text.Length && text[i + 1] == quote)
                {
                    value.Append(quote);
                    i += 2;
                    continue;
                }

                i++;
                return value.ToString();
            }

            value.Append(text[i++]);
        }
    }
}
