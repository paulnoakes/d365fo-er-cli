using D365FO.Er.Cli.Tools;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using System.Xml.XPath;
using D365FO.Er.Cli.Scaffolding;

namespace D365FO.Er.Cli.Tests;

/// <summary>
/// Tests 'scaffold format --type word': the format tree must have the shape of Microsoft's
/// Word formats, and the template's content controls must bind to its custom XML part by
/// the ExcelRange names.
/// </summary>
public sealed class WordFormatTests : IDisposable
{
    private const string Model = """
        { "records": [
            { "name": "Confirmation", "root": true, "fields": [
              { "name": "Title", "type": "string" },
              { "name": "Document", "type": "record", "of": "Document" },
              { "name": "Lines", "type": "list", "of": "Line" },
              { "name": "Company", "type": "record", "of": "Company" } ] },
            { "name": "Document", "fields": [ { "name": "SalesId", "type": "string" }, { "name": "Date", "type": "date" }, { "name": "Paid", "type": "boolean" } ] },
            { "name": "Line", "fields": [
              { "name": "ItemId", "type": "string" }, { "name": "Amount", "type": "real" },
              { "name": "Item", "type": "record", "of": "Item" }, { "name": "Notes", "type": "list", "of": "Note" } ] },
            { "name": "Item", "fields": [ { "name": "Name", "type": "string" } ] },
            { "name": "Note", "fields": [ { "name": "Text", "type": "string" } ] },
            { "name": "Company", "fields": [ { "name": "Name", "type": "string" }, { "name": "VATNumber", "type": "string" } ] } ] }
        """;

    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace W15 = "http://schemas.microsoft.com/office/word/2012/wordml";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "d365fo-er-tests", "word", Guid.NewGuid().ToString("N"));
    private readonly CliContext _context;

    public WordFormatTests()
    {
        Directory.CreateDirectory(_root);
        _context = new CliContext(IndexPath: Path.Combine(_root, "no-index.sqlite"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private JsonElement Run(params string[] args) => JsonDocument.Parse(CliApp.Run(args, _context).ToJson()).RootElement;

    private string ModelFile()
    {
        var spec = Path.Combine(_root, "model.json");
        File.WriteAllText(spec, Model);
        var json = Run("scaffold", "model", "--name", "Confirmation model", "--provider", "Test", "--spec", spec, "--out", _root + Path.DirectorySeparatorChar);
        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        return json.GetProperty("data").GetProperty("file").GetString()!;
    }

    private JsonElement Word(params string[] more) =>
        Run(["scaffold", "format", "--type", "word", "--model", ModelFile(), "--name", "Confirmation (Word)", "--provider", "Test",
            "--out", _root + Path.DirectorySeparatorChar, .. more]);

    private static XDocument Part(ZipArchive zip, string name)
    {
        using var stream = zip.GetEntry(name)!.Open();
        return XDocument.Load(stream);
    }

    [Fact]
    public void Word_format_has_ranges_cells_bindings_and_a_template_bound_by_range_names()
    {
        var json = Word("--footer", "Company");
        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        var data = json.GetProperty("data");
        var details = data.GetProperty("details");
        var root = XDocument.Load(data.GetProperty("file").GetString()!).Root!;

        Assert.Equal("ERComponentFormatTypeAttributeWord", root.Descendants("ERTextFormat").Single().Attribute("Type")!.Value);
        var component = root.Descendants("ERTextFormatExcelFileComponent").Single();
        Assert.NotNull(component.Attribute("AttachmentGuid"));
        Assert.Equal("<descr/>Confirmation (Word)", component.Element("Attachment")!.Element("ERTextFormatExcelTemplate")!.Attribute("Filename")!.Value);

        // The template is the last child, as base64.
        var template = component.Elements().Last();
        Assert.Equal("ERTextFormatExcelTemplate", template.Name.LocalName);
        Assert.Equal("Confirmation (Word).docx", template.Attribute("Filename")!.Value);
        var docx = Convert.FromBase64String(template.Element("Contents.")!.Value);
        Assert.Equal(File.ReadAllBytes(details.GetProperty("template").GetString()!), docx);

        // Ranges and cells: the list is a vertical range bound to the model list; fields of a record in a list are a nested range.
        var ranges = component.Descendants("ERTextFormatExcelRange").ToDictionary(r => r.Attribute("ExcelRange")!.Value);
        var cells = component.Descendants("ERTextFormatExcelCell").ToDictionary(r => r.Attribute("ExcelRange")!.Value);
        Assert.Equal(["Document", "Lines", "Lines_Item", "Company"], ranges.Keys);
        Assert.Equal("1", ranges["Lines"].Attribute("ReplicationDirection")!.Value);
        Assert.Null(ranges["Document"].Attribute("ReplicationDirection"));
        Assert.Equal(["Title", "Document_SalesId", "Document_Date", "Document_Paid", "Lines_ItemId", "Lines_Amount", "Lines_Item_Name", "Company_Name", "Company_VATNumber"], cells.Keys);

        var bindings = root.Descendants("ERFormatComponentPropertyBinding").ToDictionary(b => b.Attribute("Component")!.Value, b => b);
        string Binding(XElement e) => bindings[e.Attribute("ID.")!.Value].Attribute("ExpressionAsString")!.Value;
        Assert.Equal("model.Lines", Binding(ranges["Lines"]));
        Assert.Equal("model.Lines.Item.Name", Binding(cells["Lines_Item_Name"]));
        Assert.Equal("ERExpressionRealItemValue", bindings[cells["Lines_Amount"].Attribute("ID.")!.Value].Element("Expression")!.Elements().Single().Name.LocalName);
        Assert.False(bindings.ContainsKey(cells["Document_Paid"].Attribute("ID.")!.Value));
        Assert.Equal("model.Document.Paid", details.GetProperty("unbound")[0].GetProperty("field").GetString());
        Assert.Equal("model.Lines.Notes", details.GetProperty("skipped")[0].GetProperty("field").GetString());

        // The template: every content control's tag is an ExcelRange name, and its XPath finds an element of the custom XML part.
        using var zip = new ZipArchive(new MemoryStream(docx));
        var custom = Part(zip, "customXml/item1.xml");
        Assert.Equal(XName.Get("Report", "Report"), custom.Root!.Name);
        var storeId = Part(zip, "customXml/itemProps1.xml").Root!.Attributes().Single(a => a.Name.LocalName == "itemID").Value;
        var resolver = new System.Xml.XmlNamespaceManager(new System.Xml.NameTable());
        resolver.AddNamespace("ns0", "Report");

        var controls = new[] { "word/document.xml", "word/footer1.xml" }
            .SelectMany(p => Part(zip, p).Descendants(W + "sdtPr"))
            .Where(p => p.Element(W + "tag") is not null)
            .ToList();
        foreach (var c in controls)
        {
            var tag = c.Element(W + "tag")!.Attribute(W + "val")!.Value;
            var binding = c.Element(W + "dataBinding") ?? c.Element(W15 + "dataBinding")!;
            Assert.Equal(storeId, binding.Attribute(W + "storeItemID")!.Value);
            var target = custom.XPathSelectElement(binding.Attribute(W + "xpath")!.Value, resolver);
            Assert.True(target is not null, $"{tag}: {binding.Attribute(W + "xpath")!.Value}");
            Assert.Equal(tag, target!.Name.LocalName);
            Assert.True(cells.ContainsKey(tag) || ranges.ContainsKey(tag), tag);
        }

        // Every cell has a content control (the fields of a record in a list are more columns).
        Assert.Equal(cells.Keys.Order(), controls.Select(c => c.Element(W + "tag")!.Attribute(W + "val")!.Value).Where(cells.ContainsKey).Order());

        // The list is a repeating section; the company is in the footer.
        var repeating = Part(zip, "word/document.xml").Descendants(W + "sdtPr").Single(p => p.Element(W15 + "repeatingSection") is not null);
        Assert.Equal("Lines", repeating.Element(W + "tag")!.Attribute(W + "val")!.Value);
        Assert.Equal("/ns0:Report[1]/ns0:Lines", repeating.Element(W15 + "dataBinding")!.Attribute(W + "xpath")!.Value);
        Assert.Equal(["Company_Name", "Company_VATNumber"], Part(zip, "word/footer1.xml").Descendants(W + "tag").Select(t => t.Attribute(W + "val")!.Value));

        // validate accepts the file, and every binding's tree matches its text.
        var validate = Run("validate", data.GetProperty("file").GetString()!, "--aot", "off");
        Assert.True(validate.GetProperty("data").GetProperty("valid").GetBoolean(), validate.ToString());
        var check = Run("formula", "check", data.GetProperty("file").GetString()!).GetProperty("data");
        Assert.Equal(check.GetProperty("formulas").GetInt32(), check.GetProperty("same").GetInt32());
    }

    [Fact]
    public void Text_controls_allow_carriage_returns()
    {
        var data = Word("--footer", "Company").GetProperty("data");
        using var zip = new ZipArchive(File.OpenRead(data.GetProperty("details").GetProperty("template").GetString()!));
        foreach (var part in new[] { "word/document.xml", "word/footer1.xml" })
        {
            var texts = Part(zip, part).Descendants(W + "sdtPr").Elements(W + "text").ToList();
            Assert.NotEmpty(texts);
            Assert.All(texts, t => Assert.Equal("1", t.Attribute(W + "multiLine")?.Value));
        }
    }

    [Fact]
    public void Controls_and_custom_xml_hold_sample_values_unless_placeholders_are_off()
    {
        static (List<string> Controls, Dictionary<string, string> Xml) Read(JsonElement json)
        {
            using var zip = new ZipArchive(File.OpenRead(json.GetProperty("data").GetProperty("details").GetProperty("template").GetString()!));
            var controls = Part(zip, "word/document.xml").Descendants(W + "sdtContent").Select(c => string.Concat(c.Descendants(W + "t").Select(t => t.Value))).ToList();
            var xml = Part(zip, "customXml/item1.xml").Descendants().Where(e => !e.HasElements)
                .GroupBy(e => e.Name.LocalName).ToDictionary(g => g.Key, g => g.First().Value);
            return (controls, xml);
        }

        var (controls, xml) = Read(Word());
        Assert.Single(controls, c => c.Length == 0); // Paid: a boolean, which the format does not bind
        Assert.Equal("", xml["Document_Paid"]);
        Assert.Equal("2026-12-31", xml["Document_Date"]);
        Assert.Equal("1,234.56", xml["Lines_Amount"]);
        Assert.StartsWith("[", xml["Document_SalesId"]);
        Assert.Contains(xml["Document_SalesId"], controls);

        var (empty, emptyXml) = Read(Word("--placeholders", "off", "--name", "Plain (Word)"));
        Assert.All(empty, c => Assert.Empty(c));
        Assert.All(emptyXml.Values, v => Assert.Empty(v));
        Assert.Equal("INVALID_ARGUMENT", Word("--placeholders", "maybe").GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Template_writes_the_docx_of_a_format_named_after_the_configuration()
    {
        var data = Word().GetProperty("data");
        var format = data.GetProperty("file").GetString()!;
        var expected = File.ReadAllBytes(data.GetProperty("details").GetProperty("template").GetString()!);
        var folder = Path.Combine(_root, "templates");

        var json = Run("template", format, "--out", folder);
        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        var written = json.GetProperty("data").GetProperty("templates")[0].GetProperty("file").GetString()!;
        Assert.Equal(Path.Combine(folder, "Confirmation (Word).docx"), written);
        Assert.Equal(expected, File.ReadAllBytes(written));

        // An existing file is not overwritten; a file without a format is refused.
        Assert.Equal("FILE_EXISTS", Run("template", format, "--out", folder).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("NOT_A_FORMAT", Run("template", ModelFile()).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(0, json.GetProperty("data").GetProperty("templates")[0].GetProperty("placeholdersFilled").GetInt32());

        // With --placeholders on, each bound text control and its custom XML element get a sample value.
        var filled = Run("template", format, "--out", Path.Combine(_root, "filled"), "--placeholders", "on").GetProperty("data").GetProperty("templates")[0];
        Assert.True(filled.GetProperty("placeholdersFilled").GetInt32() > 0, filled.ToString());
        using var zip = new ZipArchive(File.OpenRead(filled.GetProperty("file").GetString()!));
        var xml = Part(zip, "customXml/item1.xml").Descendants().Where(e => !e.HasElements).ToDictionary(e => e.Name.LocalName, e => e.Value);
        Assert.Equal("[Sales id]", xml["Document_SalesId"]);
        var controls = Part(zip, "word/document.xml").Descendants(W + "sdt")
            .Where(c => c.Element(W + "sdtPr")?.Element(W + "tag")?.Attribute(W + "val")?.Value == "Document_SalesId");
        Assert.All(controls, c => Assert.Equal("[Sales id]", string.Concat(c.Element(W + "sdtContent")!.Descendants(W + "t").Select(t => t.Value))));
        Assert.Equal("INVALID_ARGUMENT", Run("template", format, "--placeholders", "x").GetProperty("error").GetProperty("code").GetString());

        Assert.Equal(["Document_Paid"], filled.GetProperty("placeholdersNotFilled").EnumerateArray().Select(e => e.GetString()!));

        // A cell without a value binding, or with an Enabled condition, is not always written by
        // ER, so its control keeps the template's own content. (Test input: edit a copy.)
        var partly = XDocument.Load(format);
        var cells = partly.Descendants("ERTextFormatExcelCell").ToDictionary(c => c.Attribute("ExcelRange")!.Value, c => c.Attribute("ID.")!.Value);
        partly.Descendants("ERFormatComponentPropertyBinding").Where(b => b.Attribute("Component")!.Value == cells["Document_SalesId"]).Remove();
        var title = partly.Descendants("ERFormatComponentPropertyBinding").First(b => b.Attribute("Component")!.Value == cells["Title"]);
        title.AddAfterSelf(new XElement(title.Name, new XAttribute("Component", cells["Title"]), new XAttribute("PropertyName", "Enabled"),
            new XAttribute("ExpressionAsString", "true")));
        var partlyFile = Path.Combine(_root, "partly.xml");
        partly.Save(partlyFile);
        var skipped = Run("template", partlyFile, "--out", Path.Combine(_root, "partly"), "--placeholders", "on").GetProperty("data").GetProperty("templates")[0];
        Assert.Equal(["Document_Paid", "Document_SalesId", "Title"], skipped.GetProperty("placeholdersNotFilled").EnumerateArray().Select(e => e.GetString()!));

        // --set puts a template back in the format file.
        var plain = Run("template", format, "--out", Path.Combine(_root, "plain")).GetProperty("data").GetProperty("templates")[0].GetProperty("file").GetString()!;
        var copy = Path.Combine(_root, "copy.xml");
        File.Copy(format, copy);
        var set = Run("template", copy, "--set", filled.GetProperty("file").GetString()!);
        Assert.True(set.GetProperty("ok").GetBoolean(), set.ToString());
        var back = Run("template", copy, "--out", Path.Combine(_root, "back")).GetProperty("data").GetProperty("templates")[0].GetProperty("file").GetString()!;
        Assert.Equal(File.ReadAllBytes(filled.GetProperty("file").GetString()!), File.ReadAllBytes(back));
        Assert.NotEqual(File.ReadAllBytes(plain), File.ReadAllBytes(back));
        Assert.True(Run("validate", copy, "--aot", "off").GetProperty("ok").GetBoolean());
        Assert.Equal("INVALID_TEMPLATE", Run("template", copy, "--set", copy).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Without_footer_there_is_no_footer_part()
    {
        var data = Word().GetProperty("data");
        using var zip = new ZipArchive(File.OpenRead(data.GetProperty("details").GetProperty("template").GetString()!));
        Assert.Null(zip.GetEntry("word/footer1.xml"));
        Assert.Contains(Part(zip, "word/document.xml").Descendants(W + "tag"), t => t.Attribute(W + "val")!.Value == "Company_Name");
    }

    [Theory]
    [InlineData("--footer", "Lines")]
    [InlineData("--footer", "Title")]
    [InlineData("--footer", "Nope")]
    public void Footer_must_be_a_record_field(params string[] more)
    {
        var json = Word(more);
        Assert.Equal("INVALID_ARGUMENT", json.GetProperty("error").GetProperty("code").GetString());
    }

    /// <summary>A fake d365fo that knows the enum PrintMgmtDocumentType.</summary>
    private sealed class EnumTools : IToolRunner
    {
        public string? Find(string name) => name == "d365fo" ? "d365fo" : null;

        public ToolResult Run(string toolPath, IReadOnlyList<string> arguments, TimeSpan timeout) =>
            new(0, """{"ok":true,"data":{"Name":"PrintMgmtDocumentType","EnumValues":[{"Name":"SalesOrderInvoice"},{"Name":"SalesOrderConfirmation"}]}}""", "", TimedOut: false);
    }

    private JsonElement WordWithTools(params string[] more) =>
        JsonDocument.Parse(CliApp.Run(["scaffold", "format", "--type", "word", "--model", ModelFile(), "--name", "Confirmation (Word)",
            "--provider", "Test", "--out", _root + Path.DirectorySeparatorChar, .. more],
            new CliContext(new EnumTools(), Path.Combine(_root, "no-index.sqlite"))).ToJson()).RootElement;

    [Fact]
    public void Document_type_is_a_business_document_type_tag_with_the_enum_spelling()
    {
        var json = WordWithTools("--document-type", "salesorderconfirmation");
        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        var solution = XDocument.Load(json.GetProperty("data").GetProperty("file").GetString()!).Root!.Element("Solution")!.Element("ERSolution")!;
        var tags = solution.Element("Tags")!;
        Assert.Equal("""<ERBusinessDocumentTypeTag TagId="SalesOrderConfirmation" />""",
            tags.Element("ERClassList")!.Element("Contents.")!.Elements().Single().ToString());
        Assert.Equal("Vendor", ((XElement)tags.NextNode!).Name.LocalName);
    }

    [Fact]
    public void Document_type_must_be_a_value_of_the_enum()
    {
        var json = WordWithTools("--document-type", "SalesQuotation");
        Assert.Equal("INVALID_ARGUMENT", json.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("SalesOrderConfirmation", json.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public void Document_type_is_only_for_formats()
    {
        var spec = Path.Combine(_root, "model.json");
        File.WriteAllText(spec, Model);
        var json = Run("scaffold", "model", "--name", "M", "--provider", "Test", "--spec", spec, "--document-type", "SalesOrderConfirmation",
            "--out", _root + Path.DirectorySeparatorChar);
        Assert.Equal("INVALID_ARGUMENT", json.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Footer_is_only_for_word()
    {
        var json = Run("scaffold", "format", "--type", "xml", "--footer", "Company", "--model", ModelFile(), "--name", "X", "--provider", "Test",
            "--out", _root + Path.DirectorySeparatorChar);
        Assert.Equal("INVALID_ARGUMENT", json.GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("AmountExclTax", "Amount excl tax")]
    [InlineData("VATNumber", "VAT number")]
    [InlineData("ItemId", "Item id")]
    [InlineData("Name", "Name")]
    [InlineData("Postal Code", "Postal code")]
    public void Label_splits_names_into_words(string name, string expected) => Assert.Equal(expected, Scaffolder.Label(name));
}
