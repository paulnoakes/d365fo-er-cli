using System.Text.Json;
using System.Xml.Linq;
using D365FO.Er.Cli.Scaffolding;

namespace D365FO.Er.Cli.Tests;

/// <summary>
/// Tests 'scaffold': the files it writes must have the shapes of Microsoft's exports
/// (docs/er-xml/README.md), and 'validate' must accept them.
/// </summary>
public sealed class ScaffoldCommandTests : IDisposable
{
    private static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "samples", name);

    private const string Spec = """
        { "records": [
            { "name": "Invoice", "root": true, "fields": [
              { "name": "Number", "type": "string", "label": "Invoice number" },
              { "name": "Date", "type": "date" },
              { "name": "Paid", "type": "boolean" },
              { "name": "Status", "type": "enum", "of": "Status" },
              { "name": "Customer", "type": "record", "of": "Party" },
              { "name": "Lines", "type": "list", "of": "Line" } ] },
            { "name": "Party", "fields": [ { "name": "Postal Code", "type": "string" }, { "name": "Parent", "type": "record", "of": "Party" } ] },
            { "name": "Line", "fields": [ { "name": "Amount", "type": "real" }, { "name": "Qty", "type": "integer" }, { "name": "RecId", "type": "int64" } ] } ],
          "enums": [ { "name": "Status", "values": [ "Open", { "name": "Closed", "label": "Closed" } ] } ] }
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "d365fo-er-tests", "scaffold", Guid.NewGuid().ToString("N"));
    private readonly string _out;
    private readonly CliContext _noIndex;

    public ScaffoldCommandTests()
    {
        _out = Path.Combine(_root, "out");
        Directory.CreateDirectory(_out);
        _noIndex = new CliContext(IndexPath: Path.Combine(_root, "no-index.sqlite"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static JsonElement Run(CliContext context, params string[] args) =>
        JsonDocument.Parse(CliApp.Run(args, context).ToJson()).RootElement;

    private JsonElement Ok(params string[] args) => Ok(_noIndex, args);

    private JsonElement Ok(CliContext context, params string[] args)
    {
        var json = Run(context, [.. args, "--provider", "Test provider", "--out", _out + Path.DirectorySeparatorChar]);
        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        return json.GetProperty("data");
    }

    private string Fail(params string[] args)
    {
        var json = Run(_noIndex, args);
        Assert.False(json.GetProperty("ok").GetBoolean(), json.ToString());
        return json.GetProperty("error").GetProperty("code").GetString()!;
    }

    private static XElement Load(JsonElement data) => XDocument.Load(data.GetProperty("file").GetString()!).Root!;

    private static XElement One(XElement root, string name) => root.Descendants(name).Single();

    private static string? Attr(XElement e, string name) => e.Attribute(name)?.Value;

    private string SpecFile(string json = Spec)
    {
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);
        return path;
    }

    private JsonElement ValidateOk(string file, CliContext? context = null)
    {
        var json = Run(context ?? _noIndex, "validate", file, "--aot", "off");
        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        var data = json.GetProperty("data");
        Assert.True(data.GetProperty("valid").GetBoolean(), data.ToString());
        Assert.Equal(0, data.GetProperty("counts").GetProperty("warnings").GetInt32());
        return data;
    }

    [Fact]
    public void Model_from_spec_writes_records_enums_and_labels()
    {
        var data = Ok("scaffold", "model", "--name", "Test invoice model", "--spec", SpecFile());
        var file = data.GetProperty("file").GetString()!;
        Assert.Matches(@"Test invoice model [0-9A-F-]{36},1\.xml$", file);

        var root = Load(data);
        Assert.Equal("1", Attr(root, "Number"));
        Assert.Equal("1", Attr(root, "PublicVersionNumber"));
        Assert.Equal("1", Attr(root, "VersionStatus")); // completed by default
        var solution = One(root, "ERSolution");
        Assert.Null(Attr(solution, "Base"));
        Assert.Equal("Test provider", Attr(One(root, "ERVendor"), "Name"));

        var records = root.Descendants("ERDataContainerDescriptor").ToDictionary(d => Attr(d, "Name")!);
        Assert.Equal("1", Attr(records["Invoice"], "IsRoot"));
        Assert.Null(Attr(records["Line"], "IsRoot"));
        Assert.Equal("1", Attr(records["Status"], "IsEnum"));
        Assert.Equal("Invoice", Attr(records["Invoice"], "ID."));

        var lines = records["Invoice"].Descendants("ERDataContainerDescriptorItem").Single(i => Attr(i, "Name") == "Lines");
        Assert.Equal(("11", "Line"), (Attr(lines, "Type"), Attr(lines, "TypeDescriptor")));
        var number = records["Invoice"].Descendants("ERDataContainerDescriptorItem").Single(i => Attr(i, "Name") == "Number");
        Assert.Equal("@GER_LABEL:Invoice_Number", Attr(number, "Label"));
        var label = root.Descendants("ERLabel").Single(l => Attr(l, "LabelId") == "Invoice_Number");
        Assert.Equal(("Invoice number", "en-us"), (Attr(label, "LabelValue"), Attr(label, "LanguageId")));

        // The component and the configuration refer to each other.
        var component = One(root, "ERDataModel");
        Assert.Equal(Attr(component, "ID."), Attr(One(solution, "Ref."), "ID."));
        Assert.Equal(Attr(component, "ID.") + ",1", Attr(One(root, "ERDataModelVersion"), "ID."));

        Assert.Equal(3, data.GetProperty("details").GetProperty("records").GetInt32());
        ValidateOk(file);
    }

    [Fact]
    public void Model_label_can_be_an_application_label()
    {
        var spec = """
            { "records": [ { "name": "Invoice", "root": true, "fields": [
                { "name": "Number", "type": "string", "label": "@MyModel:InvoiceNumber" },
                { "name": "Date", "type": "date", "label": "@SYS4376" },
                { "name": "Note", "type": "string", "label": "@ not a label" } ] } ] }
            """;
        var root = Load(Ok("scaffold", "model", "--name", "App labels", "--spec", SpecFile(spec)));
        var items = root.Descendants("ERDataContainerDescriptorItem").ToDictionary(i => Attr(i, "Name")!);
        Assert.Equal("@MyModel:InvoiceNumber", Attr(items["Number"], "Label"));
        Assert.Equal("@SYS4376", Attr(items["Date"], "Label"));
        Assert.StartsWith("@GER_LABEL:", Attr(items["Note"], "Label"));

        // Only the text label is written as an ER label.
        Assert.Equal(["@ not a label"], root.Descendants("ERLabel").Select(l => Attr(l, "LabelValue")!));
    }

    [Fact]
    public void Model_without_spec_has_one_empty_root()
    {
        var root = Load(Ok("scaffold", "model", "--name", "Empty model", "--root", "Document", "--status", "draft"));
        var descriptor = One(root, "ERDataContainerDescriptor");
        Assert.Equal(("Document", "1"), (Attr(descriptor, "Name"), Attr(descriptor, "IsRoot")));
        Assert.Equal("0", Attr(root, "VersionStatus"));
    }

    [Theory]
    [InlineData("""{ "records": [ { "name": "A", "root": true, "fields": [ { "name": "X", "type": "money" } ] } ] }""", "unknown type")]
    [InlineData("""{ "records": [ { "name": "A", "fields": [] } ] }""", "root")]
    [InlineData("""{ "records": [ { "name": "A", "root": true, "fields": [ { "name": "X", "type": "list" } ] } ] }""", "'of'")]
    [InlineData("""{ "records": [ { "name": "A", "root": true, "fields": [ { "name": "X", "type": "enum", "of": "A" } ] } ] }""", "spec's enums")]
    [InlineData("""{ "records": [ { "name": "A/B", "root": true } ] }""", "character")]
    [InlineData("""{ "records": [ { "name": "A", "root": true }, { "name": "a" } ] }""", "two records")]
    [InlineData("""[ 1 ]""", "JSON object")]
    [InlineData("""{ "records": [ """, "not valid JSON")]
    public void Bad_model_spec_is_refused(string spec, string message)
    {
        var json = Run(_noIndex, "scaffold", "model", "--name", "M", "--provider", "P", "--spec", SpecFile(spec), "--out", _out + "/");
        Assert.False(json.GetProperty("ok").GetBoolean());
        Assert.Equal("INVALID_SPEC", json.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains(message, json.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public void Xml_format_has_one_element_for_each_model_field_bound_to_it()
    {
        var model = Ok("scaffold", "model", "--name", "Test invoice model", "--spec", SpecFile()).GetProperty("file").GetString()!;
        var data = Ok("scaffold", "format", "--model", model, "--name", "Test invoice XML", "--file-name", "Invoice");
        var root = Load(data);
        var modelRoot = XDocument.Load(model).Root!;

        // The parent is the model configuration; the model data source names the model component.
        var modelSolution = One(modelRoot, "ERSolution");
        Assert.Equal(Attr(modelSolution, "ID.") + ",1", Attr(One(root, "ERSolution"), "Base"));
        Assert.Equal("1.1", Attr(root, "PublicVersionNumber"));
        var handler = One(root, "ERModelDataSourceHandler");
        Assert.Equal(Attr(One(modelRoot, "ERDataModel"), "ID.")!.ToLowerInvariant(), Attr(handler, "ModelGuid"));
        Assert.Equal(("Invoice", "1"), (Attr(handler, "DataContainerDescriptorName"), Attr(handler, "RevisionNumber")));

        var format = One(root, "ERTextFormat");
        Assert.Equal("ERComponentFormatTypeAttributeXML", Attr(format, "Type"));
        var mapping = One(root, "ERFormatMapping");
        Assert.Equal(Attr(format, "ID."), Attr(mapping, "Format"));
        Assert.Equal(Attr(format, "ID.") + ",1", Attr(mapping, "FormatVersion"));
        Assert.Equal("Invoice", Attr(One(root, "ERTextFormatFileComponent"), "Name"));

        var elements = format.Descendants().Where(e => Attr(e, "ID.") is not null).ToDictionary(e => Attr(e, "ID.")!);
        var bindings = root.Descendants("ERFormatComponentPropertyBinding")
            .ToDictionary(b => Attr(b, "ExpressionAsString")!, b => (Element: elements[Attr(b, "Component")!], Node: b.Element("Expression")!.Elements().Single()));

        Assert.Equal(("ERTextFormatString", "ERExpressionStringItemValue", "model/Number"),
            (bindings["model.Number"].Element.Name.LocalName, bindings["model.Number"].Node.Name.LocalName, Attr(bindings["model.Number"].Node, "ItemPath")));
        Assert.Equal("ERTextFormatDate", bindings["model.Date"].Element.Name.LocalName);
        Assert.Equal("yyyy-MM-dd", Attr(bindings["model.Date"].Element, "DateFormat"));

        // A list repeats; its fields bind with the full path.
        Assert.Equal("200", Attr(bindings["model.Lines"].Element, "Multiplicity"));
        Assert.Equal("ERExpressionListItemValue", bindings["model.Lines"].Node.Name.LocalName);
        Assert.Null(Attr(bindings["model.Lines.Amount"].Element, "Type"));
        Assert.Equal("2", Attr(bindings["model.Lines.Qty"].Element, "Type"));
        Assert.Equal("1", Attr(bindings["model.Lines.RecId"].Element, "Type"));
        Assert.Equal("ERExpressionInt64ItemValue", bindings["model.Lines.RecId"].Node.Name.LocalName);

        // A name with a space is quoted in the formula and made a valid XML name.
        var postal = bindings["model.Customer.'Postal Code'"];
        Assert.Equal("model/Customer/Postal Code", Attr(postal.Node, "ItemPath"));
        Assert.Equal("Postal_Code", Attr(postal.Element.Parent!.Parent!, "Name"));

        // Boolean and enum fields get an element but no binding; a record inside itself stops.
        var details = data.GetProperty("details");
        var unbound = details.GetProperty("unbound").EnumerateArray().Select(u => u.GetProperty("field").GetString()!).ToArray();
        Assert.Equal(["model.Paid", "model.Status"], unbound);
        Assert.Equal("model.Customer.Parent", details.GetProperty("skipped")[0].GetProperty("field").GetString());
        Assert.Equal(bindings.Count, details.GetProperty("bindings").GetInt32());
        Assert.Equal(elements.Count, details.GetProperty("elements").GetInt32());

        ValidateOk(data.GetProperty("file").GetString()!);
    }

    [Fact]
    public void Format_for_a_model_with_two_roots_needs_root_and_takes_any_record()
    {
        Assert.Equal("ROOT_REQUIRED", Fail("scaffold", "format", "--model", Sample("data-model.xml"), "--name", "F", "--provider", "P", "--out", _out + "/"));
        Assert.Equal("ROOT_NOT_FOUND", Fail("scaffold", "format", "--model", Sample("data-model.xml"), "--root", "Nope", "--name", "F", "--provider", "P", "--out", _out + "/"));

        var root = Load(Ok("scaffold", "format", "--model", Sample("data-model.xml"), "--root", "line", "--name", "Lines only"));
        Assert.Equal("Line", Attr(One(root, "ERModelDataSourceHandler"), "DataContainerDescriptorName"));
        Assert.Equal("{A1000000-0000-4000-8000-000000000001},3", Attr(One(root, "ERSolution"), "Base"));
        Assert.Equal("3.1", Attr(root, "PublicVersionNumber"));
        Assert.Equal("5", Attr(One(root, "ERModelDataSourceHandler"), "RevisionNumber"));
    }

    [Fact]
    public void Text_format_has_an_empty_file()
    {
        var data = Ok("scaffold", "format", "--model", Sample("data-model.xml"), "--root", "Payments", "--type", "text", "--name", "Text file");
        var root = Load(data);
        Assert.Equal("ERComponentFormatTypeAttributeText", Attr(One(root, "ERTextFormat"), "Type"));
        Assert.Null(One(root, "ERTextFormatFileComponent").Element("Contents."));
        Assert.Empty(root.Descendants("ERFormatComponentPropertyBinding"));
        Assert.Equal(1, data.GetProperty("details").GetProperty("elements").GetInt32());
    }

    [Fact]
    public void Mapping_names_the_model_and_its_root()
    {
        var data = Ok("scaffold", "mapping", "--model", Sample("data-model.xml"), "--root", "Payments", "--name", "Payments mapping", "--country", "GB");
        var root = Load(data);
        var mapping = One(root, "ERModelMapping");
        Assert.Equal("Payments", Attr(mapping, "DataContainerDescriptor"));
        Assert.Equal("{A1000000-0000-4000-8000-000000000002}", Attr(mapping, "Model"));
        Assert.Equal("{A1000000-0000-4000-8000-000000000002},5", Attr(mapping, "ModelVersion"));
        Assert.Equal("Sample payment model", Attr(mapping, "ModelName"));
        Assert.Equal("GB", Attr(One(root, "ERSolution"), "CountryRegionCodes"));
        ValidateOk(data.GetProperty("file").GetString()!);
    }

    [Fact]
    public void Derive_gives_each_component_a_base_and_new_ids_and_keeps_the_content()
    {
        var data = Ok("scaffold", "derive", "--from", Sample("format.xml"), "--name", "My payment file");
        var root = Load(data);
        var source = XDocument.Load(Sample("format.xml")).Root!;

        var solution = One(root, "ERSolution");
        Assert.Equal("{B2000000-0000-4000-8000-000000000001},7", Attr(solution, "Base"));
        Assert.Equal("GB, IE", Attr(solution, "CountryRegionCodes"));
        Assert.Equal("3.7.1", Attr(root, "PublicVersionNumber"));

        var format = One(root, "ERTextFormat");
        var mapping = One(root, "ERFormatMapping");
        Assert.Equal("{B2000000-0000-4000-8000-000000000002},4", Attr(format, "Base"));
        Assert.Equal("{B2000000-0000-4000-8000-000000000003},6", Attr(mapping, "Base"));
        Assert.Equal(["ID.", "Base"], format.Attributes().Take(2).Select(a => a.Name.LocalName));
        Assert.NotEqual("{B2000000-0000-4000-8000-000000000002}", Attr(format, "ID."));
        Assert.Equal(Attr(format, "ID."), Attr(mapping, "Format"));
        Assert.Equal(Attr(format, "ID.") + ",1", Attr(mapping, "FormatVersion"));
        Assert.Equal(("My payment file", "My payment file"), (Attr(format, "Name"), Attr(mapping, "Name")));

        // Format elements keep their GUIDs, so the bindings still point at them.
        string[] Ids(XElement r) => r.Descendants("ERTextFormat").Single().Descendants()
            .Select(e => Attr(e, "ID.")).OfType<string>().Order().ToArray();
        Assert.Equal(Ids(source), Ids(root));
        Assert.Equal(source.Descendants("ERFormatComponentPropertyBinding").Count(), root.Descendants("ERFormatComponentPropertyBinding").Count());

        ValidateOk(data.GetProperty("file").GetString()!);
    }

    [Fact]
    public void Derive_drops_the_delta_and_reads_mixed_case_names()
    {
        var data = Ok("scaffold", "derive", "--from", Sample("derived-format.xml"), "--name", "Derived again");
        var root = Load(data);
        Assert.Empty(root.Descendants("Delta"));
        var format = root.Descendants().Single(e => e.Name.LocalName.Equals("ERTextFormat", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("{C3000000-0000-4000-8000-000000000002},1", Attr(format, "Base"));
        Assert.Equal("3.7.2.1", Attr(root, "PublicVersionNumber"));
        Assert.Equal("Format", data.GetProperty("components")[0].GetProperty("kind").GetString());
    }

    [Fact]
    public void Model_and_source_can_be_named_from_the_index()
    {
        var files = Path.Combine(_root, "files");
        Directory.CreateDirectory(files);
        File.Copy(Sample("data-model.xml"), Path.Combine(files, "data-model.xml"));
        File.Copy(Sample("format.xml"), Path.Combine(files, "format.xml"));
        var context = new CliContext(IndexPath: Path.Combine(_root, "index.sqlite"));
        Assert.True(CliApp.Run(["index", "add", files], context).Ok);

        var format = Ok(context, "scaffold", "format", "--model", "Sample payment model", "--root", "Payments", "--name", "From the index");
        Assert.Equal("Sample payment model", format.GetProperty("configuration").GetProperty("parent").GetProperty("name").GetString());
        ValidateOk(format.GetProperty("file").GetString()!, context);

        var derived = Ok(context, "scaffold", "derive", "--from", "{B2000000-0000-4000-8000-000000000001}", "--name", "Derived from the index");
        Assert.Equal(7, derived.GetProperty("configuration").GetProperty("parent").GetProperty("version").GetInt32());

        var json = Run(context, "scaffold", "derive", "--from", "No such configuration", "--name", "X", "--provider", "P");
        Assert.Equal("NOT_FOUND", json.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Arguments_are_checked_and_files_are_not_overwritten()
    {
        Assert.Equal("MISSING_ARGUMENT", Fail("scaffold"));
        Assert.Equal("MISSING_ARGUMENT", Fail("scaffold", "model", "--name", "M"));
        Assert.Equal("MISSING_ARGUMENT", Fail("scaffold", "format", "--name", "F", "--provider", "P"));
        Assert.Equal("INVALID_ARGUMENT", Fail("scaffold", "model", "--name", "M", "--provider", "P", "--status", "shared"));
        Assert.Equal("INVALID_ARGUMENT", Fail("scaffold", "format", "--model", Sample("data-model.xml"), "--root", "Payments", "--type", "pdf", "--name", "F", "--provider", "P"));
        Assert.Equal("FILE_NOT_FOUND", Fail("scaffold", "derive", "--from", Path.Combine(_root, "missing.xml"), "--name", "D", "--provider", "P"));
        Assert.Equal("NOT_A_DATA_MODEL", Fail("scaffold", "format", "--model", Sample("format.xml"), "--name", "F", "--provider", "P", "--out", _out + "/"));

        var target = Path.Combine(_out, "fixed.xml");
        var first = Run(_noIndex, "scaffold", "model", "--name", "M", "--provider", "P", "--out", target);
        Assert.True(first.GetProperty("ok").GetBoolean(), first.ToString());
        Assert.Equal(target, first.GetProperty("data").GetProperty("file").GetString());
        Assert.Equal("FILE_EXISTS", Fail("scaffold", "model", "--name", "M", "--provider", "P", "--out", target));
    }

    [Theory]
    [InlineData(new[] { "model", "Lines", "Amount" }, "model.Lines.Amount")]
    [InlineData(new[] { "model", "Company Info", "Name" }, "model.'Company Info'.Name")]
    [InlineData(new[] { "model", "$Total" }, "model.'$Total'")]
    [InlineData(new[] { "model", "O'Brien" }, "model.'O''Brien'")]
    public void Dotted_quotes_names_that_need_it(string[] path, string expected) =>
        Assert.Equal(expected, Scaffolder.Dotted(path));

    [Theory]
    [InlineData("Postal Code", "Postal_Code")]
    [InlineData("1st", "_st")]
    [InlineData("Amount", "Amount")]
    public void XmlName_makes_valid_names(string name, string expected) =>
        Assert.Equal(expected, Scaffolder.XmlName(name));

    [Fact]
    public void Without_out_scaffold_writes_to_the_output_folder_and_creates_it()
    {
        var folder = Path.Combine(_root, "configured", "er");
        var context = _noIndex with { OutputFolderPath = folder };

        var json = Run(context, "scaffold", "model", "--name", "Output test", "--provider", "Test provider");

        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        var file = json.GetProperty("data").GetProperty("file").GetString()!;
        Assert.Equal(Path.GetFullPath(folder), Path.GetDirectoryName(file));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Out_wins_over_the_output_folder()
    {
        var context = _noIndex with { OutputFolderPath = Path.Combine(_root, "not-used") };

        var json = Run(context, "scaffold", "model", "--name", "Out test", "--provider", "Test provider", "--out", _out + Path.DirectorySeparatorChar);

        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        Assert.Equal(_out, Path.GetDirectoryName(json.GetProperty("data").GetProperty("file").GetString()));
        Assert.False(Directory.Exists(Path.Combine(_root, "not-used")));
    }

    [Fact]
    public void Without_out_scaffold_writes_to_the_workspace_output_folder()
    {
        var workspace = Path.Combine(_root, "customer");
        var working = Path.Combine(workspace, "src", "deep");
        Directory.CreateDirectory(working);
        File.WriteAllText(Path.Combine(workspace, Workspace.FileName), """{ "output": "er" }""");
        var context = _noIndex with { WorkingFolder = working };

        var json = Run(context, "scaffold", "model", "--name", "Workspace test", "--provider", "Test provider");

        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        Assert.Equal(Path.Combine(workspace, "er"), Path.GetDirectoryName(json.GetProperty("data").GetProperty("file").GetString()));
    }

    [Fact]
    public void A_broken_workspace_file_stops_scaffold()
    {
        var workspace = Path.Combine(_root, "broken");
        Directory.CreateDirectory(workspace);
        File.WriteAllText(Path.Combine(workspace, Workspace.FileName), """{ "outptu": "er" }""");
        var context = _noIndex with { WorkingFolder = workspace };

        var json = Run(context, "scaffold", "model", "--name", "Broken", "--provider", "Test provider");

        Assert.False(json.GetProperty("ok").GetBoolean());
        Assert.Equal("INVALID_WORKSPACE", json.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("outptu", json.GetProperty("error").GetProperty("message").GetString());
    }
}
