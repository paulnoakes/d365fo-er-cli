using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace D365FO.Er.Cli.Scaffolding;

/// <summary>
/// Builds a Word format from a data model: the ER format tree (Excel ranges and cells, as
/// Microsoft's Word formats use), its bindings, and a .docx template.
/// <para>
/// The template follows the shape of Microsoft's Word templates: a custom XML part with the
/// root element <c>Report</c> in the namespace <c>Report</c>, one element for each range and
/// cell (by its ExcelRange name, nested as the ranges are), and content controls whose tag
/// is the ExcelRange name and whose data binding is the XPath of that element. A list is a
/// repeating section around a table row.
/// </para>
/// </summary>
public static partial class Scaffolder
{
    /// <summary>A range or a cell of the Word format.</summary>
    private sealed record WordNode(string Name, string Label, int Type, List<string> Path, List<WordNode> Children, bool Footer = false)
    {
        public bool IsRange => Type is 10 or 11;
    }

    private sealed class WordBuilder(ModelInfo m, List<XElement> bindings, List<object> unbound, List<object> skipped)
    {
        public int Elements { get; private set; }

        /// <summary>The ranges and cells for the fields of a record.</summary>
        public List<WordNode> Nodes(string record, List<string> path, string prefix, List<string> records, int depth, bool inList, string? footer)
        {
            var nodes = new List<WordNode>();
            foreach (var f in m.Records.GetValueOrDefault(record) ?? [])
            {
                var fieldPath = path.Append(f.Name).ToList();
                var name = (prefix.Length == 0 ? "" : prefix + "_") + XmlName(f.Name);
                if (f.Type is 10 or 11)
                {
                    if (depth >= MaxDepth || records.Contains(f.Of!, StringComparer.OrdinalIgnoreCase))
                    {
                        skipped.Add(new { field = Dotted(fieldPath), record = f.Of, reason = "The record is already above this field, or the tree is too deep." });
                        continue;
                    }

                    if (f.Type == 11 && inList)
                    {
                        skipped.Add(new { field = Dotted(fieldPath), record = f.Of, reason = "A list inside a list is not laid out in the Word template. Add it in Word and in the ER format designer." });
                        continue;
                    }

                    var isFooter = footer is not null && depth == 1 && f.Name.Equals(footer, StringComparison.OrdinalIgnoreCase);
                    nodes.Add(new WordNode(name, Label(f.Name), f.Type, fieldPath,
                        Nodes(f.Of!, fieldPath, name, [.. records, f.Of!], depth + 1, inList || f.Type == 11, null), isFooter));
                    continue;
                }

                nodes.Add(new WordNode(name, Label(f.Name), f.Type, fieldPath, []));
            }

            return nodes;
        }

        /// <summary>The ERTextFormatExcelRange and ERTextFormatExcelCell elements, with their bindings.</summary>
        public List<XElement> Format(IEnumerable<WordNode> nodes)
        {
            var result = new List<XElement>();
            foreach (var n in nodes)
            {
                Elements++;
                if (n.IsRange)
                {
                    var range = El("ERTextFormatExcelRange", ("ID.", NewElementId()), ("ExcelRange", n.Name), ("Name", n.Name),
                        ("ReplicationDirection", n.Type == 11 ? "1" : null));
                    if (n.Type == 11)
                    {
                        Bind(range, "ERExpressionListItemValue", n.Path);
                    }

                    result.Add(range.WithContents(Format(n.Children)));
                    continue;
                }

                var cell = El("ERTextFormatExcelCell", ("ID.", NewElementId()), ("ExcelRange", n.Name), ("Name", n.Name));
                var node = n.Type switch
                {
                    6 => "ERExpressionStringItemValue",
                    5 => "ERExpressionRealItemValue",
                    4 => "ERExpressionIntItemValue",
                    3 => "ERExpressionInt64ItemValue",
                    7 => "ERExpressionDateItemValue",
                    14 => "ERExpressionDateTimeItemValue",
                    _ => null,
                };
                if (node is null)
                {
                    unbound.Add(new
                    {
                        field = Dotted(n.Path),
                        type = TypeName(n.Type),
                        hint = n.Type == 1
                            ? $"Bind a text formula, for example IF({Dotted(n.Path)}, \"Yes\", \"No\")."
                            : "Bind a formula that gives text, in the ER format designer.",
                    });
                }
                else
                {
                    Bind(cell, node, n.Path);
                }

                result.Add(cell);
            }

            return result;
        }

        private void Bind(XElement element, string node, List<string> path) =>
            bindings.Add(El("ERFormatComponentPropertyBinding", ("Component", Attr(element, "ID.")), ("ExpressionAsString", Dotted(path)))
                .WithChild("Expression", El(node, ("ItemPath", string.Join('/', path.Select(p => p.Replace("/", "\\/")))))));
    }

    /// <summary>"AmountExclTax" → "Amount excl tax"; "VATNumber" → "VAT number".</summary>
    public static string Label(string name)
    {
        var words = WordSplit().Matches(name).Select(w => w.Value).ToList();
        if (words.Count == 0)
        {
            return name;
        }

        return string.Join(' ', words.Select((w, i) => i == 0 || w.All(char.IsUpper) && w.Length > 1 ? w : w.ToLowerInvariant()));
    }

    [GeneratedRegex(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|\d+")]
    private static partial Regex WordSplit();

    // ------------------------------------------------------------------ .docx

    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace W15 = "http://schemas.microsoft.com/office/word/2012/wordml";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly XNamespace Report = "Report";

    private sealed class DocxWriter(string storeId, bool placeholders)
    {
        private int _id = 1000;

        public byte[] Package(string title, IReadOnlyList<WordNode> nodes)
        {
            var body = new XElement(W + "body", Paragraph(title, "Title"));
            foreach (var n in nodes.Where(n => !n.Footer))
            {
                body.Add(Block(n, ["Report"]));
            }

            var footer = nodes.FirstOrDefault(n => n.Footer);
            body.Add(new XElement(W + "sectPr",
                footer is null ? null : new XElement(W + "footerReference", new XAttribute(W + "type", "default"), new XAttribute(R + "id", "rIdFooter")),
                new XElement(W + "pgSz", new XAttribute(W + "w", 11906), new XAttribute(W + "h", 16838)),
                new XElement(W + "pgMar", new XAttribute(W + "top", 1134), new XAttribute(W + "right", 1134), new XAttribute(W + "bottom", 1134),
                    new XAttribute(W + "left", 1134), new XAttribute(W + "header", 567), new XAttribute(W + "footer", 567), new XAttribute(W + "gutter", 0))));

            var document = new XElement(W + "document", Namespaces(), body);
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                Add(zip, "[Content_Types].xml", ContentTypes(footer is not null));
                Add(zip, "_rels/.rels", Rels(("rId1", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument", "word/document.xml")));
                var documentRels = new List<(string, string, string)>
                {
                    ("rIdStyles", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles", "styles.xml"),
                    ("rIdSettings", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/settings", "settings.xml"),
                    ("rIdCustomXml", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/customXml", "../customXml/item1.xml"),
                };
                if (footer is not null)
                {
                    documentRels.Add(("rIdFooter", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/footer", "footer1.xml"));
                    Add(zip, "word/footer1.xml", new XDocument(new XElement(W + "ftr", Namespaces(), Footer(footer))));
                }

                Add(zip, "word/_rels/document.xml.rels", Rels([.. documentRels]));
                Add(zip, "word/document.xml", new XDocument(document));
                Add(zip, "word/styles.xml", Styles());
                Add(zip, "word/settings.xml", new XDocument(new XElement(W + "settings", new XAttribute(XNamespace.Xmlns + "w", W),
                    new XElement(W + "defaultTabStop", new XAttribute(W + "val", 720)))));
                Add(zip, "customXml/item1.xml", new XDocument(new XElement(Report + "Report", nodes.Select(CustomXml))));
                Add(zip, "customXml/itemProps1.xml", new XDocument(new XElement(Ds + "datastoreItem",
                    new XAttribute(XNamespace.Xmlns + "ds", Ds), new XAttribute(Ds + "itemID", storeId),
                    new XElement(Ds + "schemaRefs", new XElement(Ds + "schemaRef", new XAttribute(Ds + "uri", "Report"))))));
                Add(zip, "customXml/_rels/item1.xml.rels", Rels(("rId1", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/customXmlProps", "itemProps1.xml")));
            }

            return stream.ToArray();
        }

        private static readonly XNamespace Ds = "http://schemas.openxmlformats.org/officeDocument/2006/customXml";
        private static readonly XNamespace Pr = "http://schemas.openxmlformats.org/package/2006/relationships";
        private static readonly XNamespace Ct = "http://schemas.openxmlformats.org/package/2006/content-types";

        private static object[] Namespaces() =>
        [
            new XAttribute(XNamespace.Xmlns + "w", W), new XAttribute(XNamespace.Xmlns + "r", R),
            new XAttribute(XNamespace.Xmlns + "mc", Mc), new XAttribute(XNamespace.Xmlns + "w15", W15),
            new XAttribute(Mc + "Ignorable", "w15"),
        ];

        // ER replaces the custom XML at run time. Sample values in it show in Word (a bound
        // control shows its XML value), so the layout can be edited with realistic text.
        private XElement CustomXml(WordNode n) =>
            new(Report + n.Name, n.IsRange ? n.Children.Select(CustomXml) : placeholders ? Sample(n) : null);

        /// <summary>
        /// A sample value for a cell, by its model type. Only for types that the format binds
        /// (text, numbers, dates): ER does not write an unbound cell, so a sample there would
        /// be printed.
        /// </summary>
        private static string Sample(WordNode n) => n.Type switch
        {
            3 or 4 => "1",
            5 => "1,234.56",
            6 => "[" + n.Label + "]",
            7 => "2026-12-31",
            _ => "",
        };

        private static string XPath(IEnumerable<string> names, bool lastIndexed = true)
        {
            var list = names.ToList();
            return string.Concat(list.Select((n, i) => "/ns0:" + n + (i < list.Count - 1 || lastIndexed ? "[1]" : "")));
        }

        /// <summary>The body content for a top-level range or cell.</summary>
        private IEnumerable<XElement> Block(WordNode n, List<string> parents)
        {
            if (!n.IsRange)
            {
                yield return new XElement(W + "p", Run(n.Label + ": ", bold: true), Control(n, [.. parents, n.Name]));
                yield break;
            }

            yield return Paragraph(n.Label, "Heading1");
            yield return n.Type == 11 ? ListTable(n, parents) : RecordTable(n, [.. parents, n.Name], "");
            yield return new XElement(W + "p");
        }

        /// <summary>A record: a table of label | value rows; a record inside it adds its rows with its label first.</summary>
        private XElement RecordTable(WordNode n, List<string> path, string labelPrefix)
        {
            var table = Table([3400, 6238]);
            foreach (var row in RecordRows(n, path, labelPrefix))
            {
                table.Add(row);
            }

            return table;
        }

        private IEnumerable<XElement> RecordRows(WordNode n, List<string> path, string labelPrefix)
        {
            foreach (var c in n.Children)
            {
                if (c.IsRange)
                {
                    foreach (var row in RecordRows(c, [.. path, c.Name], labelPrefix + c.Label + " "))
                    {
                        yield return row;
                    }

                    continue;
                }

                yield return new XElement(W + "tr",
                    Cell(3400, new XElement(W + "p", Run(labelPrefix + c.Label, bold: true))),
                    Cell(6238, new XElement(W + "p", Align(c), Control(c, [.. path, c.Name]))));
            }
        }

        /// <summary>A list: a header row with the labels, and a repeating section around the value row.</summary>
        private XElement ListTable(WordNode n, List<string> parents)
        {
            var cells = Leaves(n, "").ToList();
            var width = 9638 / Math.Max(1, cells.Count);
            var table = Table(cells.Select(_ => width).ToArray());
            table.Add(new XElement(W + "tr",
                new XElement(W + "trPr", new XElement(W + "tblHeader")),
                cells.Select(c => Cell(width, new XElement(W + "p", Align(c.Node), Run(c.Label, bold: true))))));

            var listPath = parents.Append(n.Name).ToList();
            var row = new XElement(W + "tr", cells.Select(c =>
                Cell(width, new XElement(W + "p", Align(c.Node), Control(c.Node, [.. listPath, .. c.Path])))));
            table.Add(new XElement(W + "sdt",
                new XElement(W + "sdtPr",
                    new XElement(W + "alias", new XAttribute(W + "val", n.Name)),
                    new XElement(W + "tag", new XAttribute(W + "val", n.Name)),
                    new XElement(W + "id", new XAttribute(W + "val", _id++)),
                    new XElement(W15 + "dataBinding", new XAttribute(W + "prefixMappings", "xmlns:ns0='Report' "),
                        new XAttribute(W + "xpath", XPath(listPath, lastIndexed: false)), new XAttribute(W + "storeItemID", storeId)),
                    new XElement(W15 + "repeatingSection")),
                new XElement(W + "sdtContent", new XElement(W + "sdt",
                    new XElement(W + "sdtPr", new XElement(W + "id", new XAttribute(W + "val", _id++)), new XElement(W15 + "repeatingSectionItem")),
                    new XElement(W + "sdtContent", row)))));
            return table;
        }

        /// <summary>The cells of a list row: its fields, and the fields of records inside it (as more columns).</summary>
        private static IEnumerable<(WordNode Node, string Label, List<string> Path)> Leaves(WordNode n, string labelPrefix)
        {
            foreach (var c in n.Children)
            {
                if (c.IsRange)
                {
                    foreach (var (node, label, path) in Leaves(c, labelPrefix + c.Label + " "))
                    {
                        yield return (node, label, [c.Name, .. path]);
                    }
                }
                else
                {
                    yield return (c, labelPrefix + c.Label, [c.Name]);
                }
            }
        }

        /// <summary>The footer: the record's values on one line, separated by " | ".</summary>
        private IEnumerable<XElement> Footer(WordNode n)
        {
            var p = new XElement(W + "p", new XElement(W + "pPr", new XElement(W + "pStyle", new XAttribute(W + "val", "Footer")),
                new XElement(W + "jc", new XAttribute(W + "val", "center"))));
            var first = true;
            foreach (var (node, _, path) in Leaves(n, ""))
            {
                if (!first)
                {
                    p.Add(Run(" | ", bold: false));
                }

                p.Add(Control(node, ["Report", n.Name, .. path]));
                first = false;
            }

            yield return p;
        }

        /// <summary>
        /// A plain-text content control bound to the custom XML element of a cell. It allows
        /// carriage returns (multiLine), so a value with line breaks, such as an address,
        /// keeps its lines; without it Word joins them.
        /// </summary>
        private XElement Control(WordNode n, List<string> path) =>
            new(W + "sdt",
                new XElement(W + "sdtPr",
                    new XElement(W + "alias", new XAttribute(W + "val", n.Name)),
                    new XElement(W + "tag", new XAttribute(W + "val", n.Name)),
                    new XElement(W + "id", new XAttribute(W + "val", _id++)),
                    new XElement(W + "dataBinding", new XAttribute(W + "prefixMappings", "xmlns:ns0='Report' "),
                        new XAttribute(W + "xpath", XPath(path)), new XAttribute(W + "storeItemID", storeId)),
                    new XElement(W + "text", new XAttribute(W + "multiLine", "1"))),
                new XElement(W + "sdtContent", Run(placeholders ? Sample(n) : "", bold: false)));

        private static XElement? Align(WordNode n) =>
            n.Type is 3 or 4 or 5 ? new XElement(W + "pPr", new XElement(W + "jc", new XAttribute(W + "val", "right"))) : null;

        private static XElement Paragraph(string text, string style) =>
            new(W + "p", new XElement(W + "pPr", new XElement(W + "pStyle", new XAttribute(W + "val", style))), Run(text, bold: false));

        private static XElement Run(string text, bool bold) =>
            new(W + "r", bold ? new XElement(W + "rPr", new XElement(W + "b")) : null,
                new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text));

        private static XElement Table(int[] widths) =>
            new(W + "tbl",
                new XElement(W + "tblPr",
                    new XElement(W + "tblStyle", new XAttribute(W + "val", "TableGrid")),
                    new XElement(W + "tblW", new XAttribute(W + "w", 0), new XAttribute(W + "type", "auto"))),
                new XElement(W + "tblGrid", widths.Select(w => new XElement(W + "gridCol", new XAttribute(W + "w", w)))));

        private static XElement Cell(int width, XElement paragraph) =>
            new(W + "tc", new XElement(W + "tcPr", new XElement(W + "tcW", new XAttribute(W + "w", width), new XAttribute(W + "type", "dxa"))), paragraph);

        private static XDocument ContentTypes(bool footer) => new(new XElement(Ct + "Types",
            new XElement(Ct + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(Ct + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            Override("/word/document.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"),
            Override("/word/styles.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"),
            Override("/word/settings.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml"),
            footer ? Override("/word/footer1.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml") : null,
            Override("/customXml/itemProps1.xml", "application/vnd.openxmlformats-officedocument.customXmlProperties+xml")));

        private static XElement Override(string part, string type) =>
            new(Ct + "Override", new XAttribute("PartName", part), new XAttribute("ContentType", type));

        private static XDocument Rels(params (string Id, string Type, string Target)[] rels) => new(new XElement(Pr + "Relationships",
            rels.Select(r => new XElement(Pr + "Relationship", new XAttribute("Id", r.Id), new XAttribute("Type", r.Type), new XAttribute("Target", r.Target)))));

        private static XDocument Styles()
        {
            XElement Style(string type, string id, string name, params object[] content) =>
                new(W + "style", new XAttribute(W + "type", type), new XAttribute(W + "styleId", id), new XElement(W + "name", new XAttribute(W + "val", name)), content);
            XElement Size(int halfPoints) => new(W + "sz", new XAttribute(W + "val", halfPoints));
            var border = new[] { "top", "left", "bottom", "right", "insideH", "insideV" }
                .Select(b => new XElement(W + b, new XAttribute(W + "val", "single"), new XAttribute(W + "sz", 4), new XAttribute(W + "space", 0), new XAttribute(W + "color", "A6A6A6")));
            return new XDocument(new XElement(W + "styles", new XAttribute(XNamespace.Xmlns + "w", W),
                new XElement(W + "docDefaults",
                    new XElement(W + "rPrDefault", new XElement(W + "rPr",
                        new XElement(W + "rFonts", new XAttribute(W + "ascii", "Calibri"), new XAttribute(W + "hAnsi", "Calibri"), new XAttribute(W + "cs", "Calibri")),
                        Size(20))),
                    new XElement(W + "pPrDefault", new XElement(W + "pPr", new XElement(W + "spacing", new XAttribute(W + "after", 60))))),
                Style("paragraph", "Normal", "Normal", new XAttribute(W + "default", 1)),
                Style("paragraph", "Title", "Title", new XElement(W + "basedOn", new XAttribute(W + "val", "Normal")),
                    new XElement(W + "pPr", new XElement(W + "spacing", new XAttribute(W + "after", 240))),
                    new XElement(W + "rPr", new XElement(W + "b"), Size(36))),
                Style("paragraph", "Heading1", "heading 1", new XElement(W + "basedOn", new XAttribute(W + "val", "Normal")),
                    new XElement(W + "pPr", new XElement(W + "keepNext"), new XElement(W + "spacing", new XAttribute(W + "before", 240), new XAttribute(W + "after", 80)),
                        new XElement(W + "outlineLvl", new XAttribute(W + "val", 0))),
                    new XElement(W + "rPr", new XElement(W + "b"), Size(26))),
                Style("paragraph", "Footer", "footer", new XElement(W + "basedOn", new XAttribute(W + "val", "Normal")), new XElement(W + "rPr", Size(16))),
                Style("table", "TableGrid", "Table Grid",
                    new XElement(W + "tblPr", new XElement(W + "tblBorders", border),
                        new XElement(W + "tblCellMar", new XElement(W + "left", new XAttribute(W + "w", 85), new XAttribute(W + "type", "dxa")),
                            new XElement(W + "right", new XAttribute(W + "w", 85), new XAttribute(W + "type", "dxa")))))));
        }

        private static void Add(ZipArchive zip, string name, XDocument xml)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            using var stream = entry.Open();
            var bytes = Encoding.UTF8.GetBytes(new XDeclaration("1.0", "UTF-8", "yes") + Environment.NewLine + xml.ToString(SaveOptions.DisableFormatting));
            stream.Write(bytes);
        }
    }

    /// <summary>The Word format's file component, its template and the .docx bytes.</summary>
    private static (XElement FileComponent, byte[] Docx, int Elements) WordFileComponent(
        ModelInfo m, string record, string componentName, string title, string templateName, string? footer,
        List<XElement> bindings, List<object> unbound, List<object> skipped, bool placeholders, bool keepEmbeddedFonts)
    {
        if (footer is not null && !(m.Records.GetValueOrDefault(record) ?? []).Any(f => f.Type == 10 && f.Name.Equals(footer, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ScaffoldException("INVALID_ARGUMENT", $"--footer must name a record field of '{record}'.");
        }

        var builder = new WordBuilder(m, bindings, unbound, skipped);
        var nodes = builder.Nodes(record, ["model"], "", [record], 1, false, footer);
        var contents = builder.Format(nodes);
        var docx = new DocxWriter("{" + Guid.NewGuid().ToString().ToUpperInvariant() + "}", placeholders).Package(title, nodes);
        if (!keepEmbeddedFonts)
        {
            docx = EmbeddedFonts.Remove(docx).Docx;
        }

        var component = El("ERTextFormatExcelFileComponent", ("ID.", NewElementId()), ("AttachmentGuid", NewElementId()), ("Name", componentName));
        component.Add(
            new XElement("Attachment", El("ERTextFormatExcelTemplate", ("Filename", "<descr/>" + title))),
            new XElement("FormattingParameters", El("ERFormattingParameters", ("NumericFormat", "#,##0.00"))));
        component.WithContents(contents);
        component.Add(El("ERTextFormatExcelTemplate", ("Filename", templateName))
            .With(new XElement("Contents.", Convert.ToBase64String(docx))));
        return (component, docx, builder.Elements);
    }
}
