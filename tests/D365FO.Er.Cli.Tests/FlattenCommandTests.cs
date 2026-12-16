using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using D365FO.Er.Cli.Scaffolding;
using D365FO.Er.Cli.Tools;

namespace D365FO.Er.Cli.Tests;

/// <summary>
/// Tests 'scaffold flatten': a model, a model mapping and a format become new configurations
/// that keep only what the format uses, and 'validate' accepts them.
/// </summary>
public sealed class FlattenCommandTests : IDisposable
{
    private const string Model = """
        { "records": [
            { "name": "Invoice", "root": true, "fields": [
              { "name": "Number", "type": "string", "label": "Invoice number" },
              { "name": "Date", "type": "date", "label": "Invoice date" },
              { "name": "Status", "type": "enum", "of": "Status" },
              { "name": "Customer", "type": "record", "of": "Party" },
              { "name": "Lines", "type": "list", "of": "Line" },
              { "name": "Totals", "type": "list", "of": "Total" } ] },
            { "name": "Party", "fields": [ { "name": "Postal Code", "type": "string" } ] },
            { "name": "Line", "fields": [ { "name": "Amount", "type": "real" }, { "name": "Qty", "type": "integer" } ] },
            { "name": "Total", "fields": [ { "name": "Qty", "type": "integer" }, { "name": "Amount", "type": "real" } ] } ],
          "enums": [ { "name": "Status", "values": [ "Open", { "name": "Closed", "label": "Closed" } ] }, { "name": "Unused", "values": [ "A" ] } ] }
        """;

    private const string Mapping = """
        { "datasources": [
            { "name": "Source", "object": "MyDP", "rdp": true },
            { "name": "Enums", "container": true },
            { "name": "NoYes", "parent": "Enums", "enum": "NoYes" },
            { "name": "Cust", "tableRecords": "CustTable" },
            { "name": "$Header", "formula": "FIRSTORNULL(Source.getHeader)" },
            { "name": "$Lines", "formula": "WHERE(Source.getLines, Source.getLines.Show = Enums.NoYes.Yes)" },
            { "name": "$ByQty", "groupBy": "$Lines", "fields": [ "Qty" ], "aggregations": [ { "name": "Total", "field": "Amount" } ] } ],
          "bindings": {
            "Number": "'$Header'.InvoiceId",
            "Date": "'$Header'.InvoiceDate",
            "Customer/Postal Code": "Cust.AccountNum",
            "Lines": "'$Lines'",
            "Lines/Amount": "'$Lines'.Amount",
            "Lines/Qty": "'$Lines'.Qty",
            "Totals": "'$ByQty'",
            "Totals/Qty": "'$ByQty'.grouped.Qty",
            "Totals/Amount": "'$ByQty'.aggregated.Total" },
          "types": {
            "Source/getHeader": "list", "Source/getHeader/InvoiceId": "string", "Source/getHeader/InvoiceDate": "date",
            "Source/getLines": "list", "Source/getLines/Show": "enum", "Source/getLines/Amount": "real", "Source/getLines/Qty": "integer",
            "Cust/AccountNum": "string" } }
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "d365fo-er-tests", "flatten", Guid.NewGuid().ToString("N"));
    private readonly string _in;
    private readonly string _out;
    private readonly CliContext _context;

    public FlattenCommandTests()
    {
        _in = Path.Combine(_root, "in");
        _out = Path.Combine(_root, "out");
        Directory.CreateDirectory(_in);
        Directory.CreateDirectory(_out);
        _context = new CliContext(new NoTools(), IndexPath: Path.Combine(_root, "index.sqlite"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private sealed class NoTools : IToolRunner
    {
        public string? Find(string name) => null;

        public ToolResult Run(string path, IReadOnlyList<string> arguments, TimeSpan timeout) => throw new InvalidOperationException("must not run");
    }

    private JsonElement Run(params string[] args) => JsonDocument.Parse(CliApp.Run(args, _context).ToJson()).RootElement;

    private static JsonElement Ok(JsonElement json)
    {
        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        return json.GetProperty("data");
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_in, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static string? Attr(XElement e, string name) => e.Attribute(name)?.Value;

    /// <summary>A model, a mapping and an XML format that does not use Customer and Totals.</summary>
    private (string Model, string Mapping, string Format) Sources()
    {
        var folder = _in + Path.DirectorySeparatorChar;
        var model = Ok(Run("scaffold", "model", "--name", "Big model", "--provider", "Source", "--spec", Write("model.json", Model), "--out", folder))
            .GetProperty("file").GetString()!;
        var mapping = Ok(Run("scaffold", "mapping", "--model", model, "--name", "Big mapping", "--provider", "Source",
            "--spec", Write("mapping.json", Mapping), "--aot", "off", "--out", folder)).GetProperty("file").GetString()!;
        var format = Ok(Run("scaffold", "format", "--model", model, "--name", "Big format", "--provider", "Source",
            "--file-name", "Invoice", "--out", folder)).GetProperty("file").GetString()!;

        // Make the format use less of the model than all of it: this is the test input, not a CLI output.
        var doc = XDocument.Load(format);
        doc.Descendants("ERFormatComponentPropertyBinding")
            .Where(b => b.Descendants().Attributes("ItemPath").Any(a => a.Value.Contains("/Customer") || a.Value.Contains("/Totals")))
            .Remove();

        // ... and an enum field, which 'scaffold format' does not bind.
        var number = doc.Descendants("ERFormatComponentPropertyBinding")
            .First(b => b.Descendants().Attributes("ItemPath").Any(a => a.Value.EndsWith("/Number", StringComparison.Ordinal)));
        var status = new XElement(number);
        foreach (var path in status.Descendants().Attributes("ItemPath"))
        {
            path.Value = path.Value.Replace("/Number", "/Status", StringComparison.Ordinal);
        }

        number.AddAfterSelf(status);
        doc.Save(format);
        return (model, mapping, format);
    }

    private string FlattenSpec(string model, string mapping, string format, string extra = "") => Write("flatten.json", $$"""
        { "model": { "file": "{{Path.GetFileName(model)}}", "name": "Small model" },
          "mapping": { "file": "{{Path.GetFileName(mapping)}}", "name": "Small mapping" },
          "formats": [ { "file": "{{Path.GetFileName(format)}}", "name": "Small format" } ]{{extra}} }
        """);

    [Fact]
    public void Flatten_keeps_only_what_the_format_uses_and_the_files_validate()
    {
        var (model, mapping, format) = Sources();
        var data = Ok(Run("scaffold", "flatten", "--spec", FlattenSpec(model, mapping, format),
            "--provider", "Target", "--out", _out + Path.DirectorySeparatorChar));

        // The model: Invoice without Customer and Totals; Line; the enum Status. Not Party, Total or Unused.
        var newModel = XDocument.Load(data.GetProperty("model").GetProperty("file").GetString()!).Root!;
        var solution = newModel.Descendants("ERSolution").Single();
        Assert.Null(Attr(solution, "Base"));
        Assert.Equal("Small model", Attr(solution, "Name"));
        var records = newModel.Descendants("ERDataContainerDescriptor").ToDictionary(d => Attr(d, "Name")!);
        Assert.Equal(["Invoice", "Line", "Status"], records.Keys.Order());
        Assert.Equal("1", Attr(records["Invoice"], "IsRoot"));
        Assert.Equal(["Date", "Lines", "Number", "Status"],
            records["Invoice"].Descendants("ERDataContainerDescriptorItem").Select(i => Attr(i, "Name")!).Order());
        var modelId = Attr(newModel.Descendants("ERDataModel").Single(), "ID.")!;

        // The labels of the kept fields are copied.
        var labels = newModel.Descendants("ERLabel").Select(l => Attr(l, "LabelValue")).ToList();
        Assert.Contains("Invoice number", labels);

        // The mapping: no bindings for Customer and Totals, and no Cust or $ByQty data source.
        var newMapping = XDocument.Load(data.GetProperty("mapping").GetProperty("file").GetString()!).Root!;
        var component = newMapping.Descendants("ERModelMapping").Single();
        Assert.Equal((modelId, modelId + ",1", "Small model", "Small mapping"),
            (Attr(component, "Model"), Attr(component, "ModelVersion"), Attr(component, "ModelName"), Attr(component, "Name")));
        Assert.Null(Attr(component, "Base"));
        Assert.Equal(["Date", "Lines", "Lines/Amount", "Lines/Qty", "Number"],
            newMapping.Descendants("ERDataContainerPathBinding").Select(b => Attr(b, "Path")!).Order());
        var sources = newMapping.Descendants("ERModelItemValueDefinition").Select(v => Attr(v, "Name")!).ToHashSet();
        Assert.Superset(new HashSet<string> { "Source", "Enums", "NoYes", "$Header", "$Lines" }, sources);
        Assert.DoesNotContain("Cust", sources);
        Assert.DoesNotContain("$ByQty", sources);
        Assert.Equal(7, data.GetProperty("mapping").GetProperty("dataSourcesBefore").GetInt32());
        Assert.Equal(9, data.GetProperty("mapping").GetProperty("bindingsBefore").GetInt32());

        // The format: no base, model data source on the new model version 1, a new ID.
        var newFormat = XDocument.Load(data.GetProperty("formats")[0].GetProperty("file").GetString()!).Root!;
        Assert.Null(Attr(newFormat.Descendants("ERTextFormat").Single(), "Base"));
        Assert.Empty(newFormat.Descendants("Delta"));
        var handler = newFormat.Descendants("ERModelDataSourceHandler").Single();
        Assert.Equal((modelId.ToLowerInvariant(), "1"), (Attr(handler, "ModelGuid"), Attr(handler, "RevisionNumber")));
        Assert.Equal(Attr(solution, "ID.") + ",1", Attr(newFormat.Descendants("ERSolution").Single(), "Base"));
        Assert.NotEqual(Attr(XDocument.Load(format).Descendants("ERTextFormat").Single(), "ID."),
            Attr(newFormat.Descendants("ERTextFormat").Single(), "ID."));

        // All three validate against each other through the index.
        Assert.True(CliApp.Run(["index", "add", _out], _context).Ok);
        foreach (var file in Directory.GetFiles(_out, "*.xml"))
        {
            var json = Ok(Run("validate", file, "--aot", "off"));
            var summary = json.GetProperty("counts");
            Assert.True(summary.GetProperty("errors").GetInt32() + summary.GetProperty("warnings").GetInt32() == 0, json.ToString());
        }
    }

    [Fact]
    public void Flatten_can_leave_out_model_captions_and_other_languages()
    {
        var (model, mapping, format) = Sources();
        var data = Ok(Run("scaffold", "flatten", "--spec",
            FlattenSpec(model, mapping, format, """, "labels": { "languages": [ "EN-US" ], "model": false }"""),
            "--provider", "Target", "--out", _out + Path.DirectorySeparatorChar));

        // Captions of records and fields go; the label of an enum value stays, because a format can print it.
        var newModel = XDocument.Load(data.GetProperty("model").GetProperty("file").GetString()!).Root!;
        var invoice = newModel.Descendants("ERDataContainerDescriptor").Single(d => Attr(d, "Name") == "Invoice");
        Assert.DoesNotContain(invoice.DescendantsAndSelf().Attributes(), a => a.Value.Contains("GER_LABEL", StringComparison.Ordinal));
        var closed = newModel.Descendants("ERDataContainerDescriptorItem").Single(i => Attr(i, "Name") == "Closed");
        Assert.Contains("GER_LABEL", Attr(closed, "Label"));
        Assert.Equal(["Closed"], newModel.Descendants("ERLabel").Select(l => Attr(l, "LabelValue")!));
        Assert.True(data.GetProperty("model").GetProperty("labelReferencesRemoved").GetInt32() >= 2);

        // Only the languages asked for are copied.
        Assert.All(newModel.Descendants("ERLabel"), l => Assert.Equal("en-us", Attr(l, "LanguageId"), ignoreCase: true));

        var none = Ok(Run("scaffold", "flatten", "--spec",
            FlattenSpec(model, mapping, format, """, "labels": { "languages": [ "sv" ] }""").Replace("Small", "Other"),
            "--provider", "Target", "--out", _out + Path.DirectorySeparatorChar));
        Assert.Empty(XDocument.Load(none.GetProperty("model").GetProperty("file").GetString()!).Descendants("ERLabel"));
        Assert.Contains("Invoice_Number", none.GetProperty("model").GetProperty("labelsNotFound").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Flatten_checks_its_spec_and_writes_nothing_on_an_error()
    {
        var (model, mapping, format) = Sources();
        string Fail(string spec)
        {
            var json = Run("scaffold", "flatten", "--spec", spec, "--provider", "Target", "--out", _out + Path.DirectorySeparatorChar);
            Assert.False(json.GetProperty("ok").GetBoolean(), json.ToString());
            return json.GetProperty("error").GetProperty("code").GetString()!;
        }

        Assert.Equal("MISSING_ARGUMENT", Run("scaffold", "flatten", "--provider", "Target").GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("INVALID_SPEC", Fail(Write("bad.json", """{ "model": { "file": "m.xml" } }""")));
        Assert.Equal("INVALID_SPEC", Fail(Write("same.json", $$"""
            { "model": { "file": "{{Path.GetFileName(model)}}", "name": "Same" },
              "mapping": { "file": "{{Path.GetFileName(mapping)}}", "name": "Same" },
              "formats": [ { "file": "{{Path.GetFileName(format)}}", "name": "F" } ] }
            """)));
        var noComponent = File.ReadAllText(FlattenSpec(model, mapping, format))
            .Replace("\"name\": \"Small mapping\"", "\"component\": \"No such mapping\", \"name\": \"Small mapping\"", StringComparison.Ordinal);
        Assert.Equal("MAPPING_NOT_FOUND", Fail(Write("component.json", noComponent)));
        Assert.Empty(Directory.GetFiles(_out));
    }

    [Fact]
    public void Embedded_fonts_are_removed_from_a_word_template()
    {
        const string w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        const string r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var parts = new Dictionary<string, string>
        {
            ["[Content_Types].xml"] = """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="xml" ContentType="application/xml"/><Default Extension="odttf" ContentType="application/vnd.openxmlformats-officedocument.obfuscatedFont"/></Types>""",
            ["word/document.xml"] = $"""<w:document xmlns:w="{w}"><w:body><w:p/></w:body></w:document>""",
            ["word/fontTable.xml"] = $"""<w:fonts xmlns:w="{w}" xmlns:r="{r}"><w:font w:name="Body"><w:embedRegular r:id="rId1" w:fontKey="(key)"/></w:font></w:fonts>""",
            ["word/settings.xml"] = $"""<w:settings xmlns:w="{w}"><w:embedTrueTypeFonts/><w:saveSubsetFonts/><w:zoom w:percent="100"/></w:settings>""",
            ["word/_rels/fontTable.xml.rels"] = """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/font" Target="fonts/font1.odttf"/></Relationships>""",
            ["word/fonts/font1.odttf"] = new string('x', 5000),
        };
        using var input = new MemoryStream();
        using (var zip = new ZipArchive(input, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in parts)
            {
                using var s = zip.CreateEntry(name).Open();
                s.Write(Encoding.UTF8.GetBytes(text));
            }
        }

        var (docx, removed) = EmbeddedFonts.Remove(input.ToArray());
        Assert.Equal(5000, removed);
        using var result = new ZipArchive(new MemoryStream(docx));
        string Text(string name)
        {
            using var s = new StreamReader(result.GetEntry(name)!.Open());
            return s.ReadToEnd();
        }

        Assert.Null(result.GetEntry("word/fonts/font1.odttf"));
        Assert.Null(result.GetEntry("word/_rels/fontTable.xml.rels"));
        Assert.DoesNotContain("embedRegular", Text("word/fontTable.xml"));
        Assert.Contains("w:name=\"Body\"", Text("word/fontTable.xml"));
        Assert.DoesNotContain("embedTrueTypeFonts", Text("word/settings.xml"));
        Assert.Contains("zoom", Text("word/settings.xml"));
        Assert.DoesNotContain("odttf", Text("[Content_Types].xml"));
        Assert.Contains("word/document.xml", result.Entries.Select(e => e.FullName));

        // A template without embedded fonts is returned as it is.
        Assert.Same(docx, EmbeddedFonts.Remove(docx).Docx);
    }
}
