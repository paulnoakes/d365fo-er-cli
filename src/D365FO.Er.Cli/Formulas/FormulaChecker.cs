using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace D365FO.Er.Cli.Formulas;

/// <summary>One formula whose text and stored tree do not agree.</summary>
/// <param name="Holder">The XML element that holds the formula, with its key attribute.</param>
/// <param name="Code">SAME is never reported; DIFFERENT, or the compiler's error code.</param>
/// <param name="Detail">The first line that differs (stored / compiled), or the compiler's message.</param>
public sealed record FormulaIssue(string Holder, string Text, string Code, string Detail);

/// <summary>The result of checking the formulas of one file.</summary>
public sealed record FormulaCheckResult(int Formulas, int Same, int Skipped, IReadOnlyList<FormulaIssue> Issues, int IssueCount);

/// <summary>
/// Compiles the text (ExpressionAsString) of every formula in a configuration file and
/// compares the result with the tree stored next to it (&lt;Expression&gt;). The types of
/// paths, method calls and the binding target come from the stored tree itself, so no data
/// model or AOT is needed. A difference means that the text was changed without the tree,
/// that the tree was written by an older ER version, or that the compiler is wrong.
/// </summary>
public static class FormulaChecker
{
    private static readonly Dictionary<string, ErType> ItemValueTypes = new()
    {
        ["BooleanItemValue"] = ErType.Boolean, ["GuidItemValue"] = ErType.Guid, ["Int64ItemValue"] = ErType.Int64,
        ["IntItemValue"] = ErType.Integer, ["RealItemValue"] = ErType.Real, ["StringItemValue"] = ErType.String,
        ["DateItemValue"] = ErType.Date, ["TimeItemValue"] = ErType.Time, ["EnumItemValue"] = ErType.Enum,
        ["DataContainerItemValue"] = ErType.Record, ["ListItemValue"] = ErType.RecordList,
        ["ContainerItemValue"] = ErType.Container, ["DateTimeItemValue"] = ErType.DateTime,
    };

    private static readonly Dictionary<string, (ErType Type, SlotType Slot)> Adapters = new()
    {
        ["RealAdapter"] = (ErType.Real, SlotType.Real), ["IntAdapter"] = (ErType.Integer, SlotType.Integer),
        ["Int64Adapter"] = (ErType.Int64, SlotType.Int64), ["StringAdapter"] = (ErType.String, SlotType.String),
        ["BooleanAdapter"] = (ErType.Boolean, SlotType.Boolean), ["DateAdapter"] = (ErType.Date, SlotType.Date),
        ["DateTimeAdapter"] = (ErType.DateTime, SlotType.DateTime), ["EnumAdapter"] = (ErType.Enum, SlotType.Enum),
        ["ListAdapter"] = (ErType.RecordList, SlotType.List), ["DataContainerAdapter"] = (ErType.Record, SlotType.Record),
        ["ContainerAdapter"] = (ErType.Container, SlotType.Container), ["GuidAdapter"] = (ErType.Guid, SlotType.Guid),
    };

    public static FormulaCheckResult Check(string path, int maxIssues)
    {
        int formulas = 0, same = 0, skipped = 0, issueCount = 0;
        var issues = new List<FormulaIssue>();
        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        reader.MoveToContent();
        string? parentPath = null;
        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "ERModelItemDefinition")
            {
                // '@' in a calculated field stands for the data source path that holds it.
                parentPath = reader.GetAttribute("ParentPath") ?? "";
            }

            if (reader.NodeType != XmlNodeType.Element || reader.GetAttribute("ExpressionAsString") is null)
            {
                reader.Read();
                continue;
            }

            // A holder can hold more formulas (validation conditions); read it whole.
            var holder = (XElement)XNode.ReadFrom(reader);
            foreach (var h in holder.DescendantsAndSelf().Where(x => x.Attribute("ExpressionAsString") is not null))
            {
                var stored = h.Element("Expression")?.Elements().FirstOrDefault();
                if (stored is null)
                {
                    continue;
                }

                if (stored.DescendantsAndSelf().Any(x => x.Name.LocalName.StartsWith("ERExpressionValidation", StringComparison.Ordinal)
                                                         || x.Name.LocalName.StartsWith("erExpression", StringComparison.Ordinal)))
                {
                    skipped++;
                    continue;
                }

                formulas++;
                var issue = Compare(h, stored, h.Name.LocalName == "ERModelExpressionItem" ? parentPath : null);
                if (issue is null)
                {
                    same++;
                }
                else if (issueCount++ < maxIssues)
                {
                    issues.Add(issue);
                }
            }
        }

        return new FormulaCheckResult(formulas, same, skipped, issues, issueCount);
    }

    private static FormulaIssue? Compare(XElement holder, XElement stored, string? parentPath)
    {
        var text = holder.Attribute("ExpressionAsString")!.Value;
        var types = new Dictionary<string, ErType>();
        var calls = new Dictionary<string, ErType>();
        foreach (var n in stored.DescendantsAndSelf())
        {
            var tag = Tag(n);
            if (n.Attribute("ItemPath")?.Value is { } itemPath && ItemValueTypes.TryGetValue(tag, out var type))
            {
                types[itemPath] = type;
            }
            else if (Adapters.TryGetValue(tag, out var adapter) && n.Element("Expression")?.Elements().FirstOrDefault() is { } inner)
            {
                // What ER knew about a run-time value: the type of the adapter around it.
                if (Tag(inner) == "GenericCall")
                {
                    calls[inner.Attribute("ItemPath")!.Value] = adapter.Type;
                }
                else if (Tag(inner) == "GenericRelativeItemValue" && SourceOf(inner) is { } source)
                {
                    types[source] = adapter.Type;
                }
            }
        }

        SlotType? target = Adapters.TryGetValue(Tag(stored), out var root) ? root.Slot : Tag(stored) == "RealConstant" ? SlotType.Real : null;
        var at = parentPath is null ? CurrentPath(text, types.Keys)
            : parentPath.Length == 0 ? [] : FormulaCompiler.SplitItemPath(parentPath);
        var key = holder.Name.LocalName + (Key(holder) is { } k ? $" {k}" : "");
        try
        {
            var compiled = new FormulaCompiler(new DictionaryTypeResolver(types, calls), at).Compile(text, target);
            var want = Canonical(stored).Split('\n');
            var got = Canonical(compiled.Node).Split('\n');
            var line = 0;
            while (line < Math.Min(want.Length, got.Length) && want[line] == got[line])
            {
                line++;
            }

            return line == want.Length && line == got.Length
                ? null
                : new FormulaIssue(key, text, "DIFFERENT",
                    $"stored: {(line < want.Length ? want[line].Trim() : "(end)")}; compiled: {(line < got.Length ? got[line].Trim() : "(end)")}");
        }
        catch (FormulaException ex)
        {
            return new FormulaIssue(key, text, ex.Code, ex.Message);
        }
    }

    private static string? Key(XElement holder) =>
        holder.Attribute("Component") is { } c ? $"Component={c.Value}"
        : holder.Attribute("Path") is { } p ? $"Path={p.Value}"
        : holder.Attribute("ID.") is { } id ? $"ID={id.Value}"
        : null;

    private static string Tag(XElement e) => e.Name.LocalName.Replace("ERExpression", "", StringComparison.Ordinal);

    /// <summary>What '@' stands for: the folder of a stored path that ends with the rest of the first '@.' path.</summary>
    private static List<string>? CurrentPath(string text, IEnumerable<string> paths)
    {
        var at = text.IndexOf("@.", StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        List<Token> tokens;
        try
        {
            tokens = Lexer.Tokenize(text[(at + 2)..]);
        }
        catch (FormulaException)
        {
            return null; // "@." inside a text constant
        }

        if (tokens[0].Kind is not (TokenKind.Name or TokenKind.QuotedName))
        {
            return null;
        }

        var rest = "/" + tokens[0].Text;
        var full = paths.FirstOrDefault(p => p.EndsWith(rest, StringComparison.Ordinal));
        return full?[..^rest.Length].Split('/').ToList();
    }

    /// <summary>The data source path of the records that a stored node gives, when it can be told.</summary>
    private static string? SourceOf(XElement n)
    {
        XElement? Slot(string name) => n.Element(name)?.Elements().FirstOrDefault();
        var tag = Tag(n);
        return tag switch
        {
            "ListItemValue" or "DataContainerItemValue" => n.Attribute("ItemPath")?.Value,
            "ListFirstOrNull" or "ListFirst" or "ListWhere" or "ListFilter" or "ListReverse" or "ListIndex" or "ListFirstList"
                => Slot("List") is { } l ? SourceOf(l) : null,
            "ListOrderBy" => n.Element("Contents.")?.Elements().FirstOrDefault() is { } o ? SourceOf(o) : null,
            "GenericRelativeItemValue" => Slot("DataContainer") is { } c && SourceOf(c) is { } s ? s + "/" + n.Attribute("RelativePath")!.Value : null,
            _ when Adapters.ContainsKey(tag) => Slot("Expression") is { } e ? SourceOf(e) : null,
            _ => null,
        };
    }

    /// <summary>
    /// A tree as text, without harmless differences: slot order, default values written out
    /// (Value="", "0", "0.0"), and the two spellings of the LEN node.
    /// </summary>
    public static string Canonical(XElement e, int depth = 0)
    {
        var tag = Tag(e);
        if (tag == "STringLen")
        {
            tag = "StringLen";
        }

        var sb = new StringBuilder().Append(' ', depth * 2).Append(tag);
        foreach (var a in e.Attributes().OrderBy(a => a.Name.LocalName, StringComparer.Ordinal))
        {
            if (a.Name.LocalName == "Value" && (a.Value is "" or "0" or "0.0"))
            {
                continue;
            }

            sb.Append(' ').Append(a.Name.LocalName).Append("=\"").Append(a.Value).Append('"');
        }

        sb.Append('\n');
        IEnumerable<XElement> children = e.Elements();
        var isNode = e.Name.LocalName.StartsWith("ERExpression", StringComparison.Ordinal);
        if (isNode)
        {
            children = children.OrderBy(c => c.Name.LocalName == "Contents." ? "" : c.Name.LocalName, StringComparer.Ordinal);
        }

        foreach (var child in children)
        {
            sb.Append(Canonical(child, depth + 1));
        }

        return sb.ToString();
    }
}
