using System.Text.Json;
using System.Xml.Linq;

namespace D365FO.Er.Cli.Tests;

/// <summary>
/// Tests 'modify' on data models (docs/design/modify.md): the next version keeps the GUIDs,
/// the input file is not changed, 'validate' accepts the result, and changes that would break
/// bindings or a derived component are refused with nothing written.
/// </summary>
public sealed class ModifyCommandTests : IDisposable
{
    private const string ModelSpec = """
        { "records": [
            { "name": "Invoice", "root": true, "fields": [
              { "name": "Amount", "type": "real", "label": "Amount" },
              { "name": "Customer", "type": "record", "of": "Party" },
              { "name": "Number", "type": "string" },
              { "name": "Status", "type": "enum", "of": "Status" } ] },
            { "name": "Party", "fields": [ { "name": "Name", "type": "string" } ] } ],
          "enums": [ { "name": "Status", "values": [ "Open", "Closed" ] } ] }
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "d365fo-er-tests", "modify", Guid.NewGuid().ToString("N"));
    private readonly string _out;
    private readonly CliContext _noIndex;

    public ModifyCommandTests()
    {
        _out = Path.Combine(_root, "out");
        Directory.CreateDirectory(_out);
        _noIndex = new CliContext(IndexPath: Path.Combine(_root, "no-index.sqlite"), OutputFolderPath: _out);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static JsonElement Run(CliContext context, params string[] args) =>
        JsonDocument.Parse(CliApp.Run(args, context).ToJson()).RootElement;

    private static JsonElement Ok(CliContext context, params string[] args)
    {
        var json = Run(context, args);
        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        return json.GetProperty("data");
    }

    private static (string Code, JsonElement Json) Fail(CliContext context, params string[] args)
    {
        var json = Run(context, args);
        Assert.False(json.GetProperty("ok").GetBoolean(), json.ToString());
        return (json.GetProperty("error").GetProperty("code").GetString()!, json);
    }

    private string File(string json)
    {
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".json");
        System.IO.File.WriteAllText(path, json);
        return path;
    }

    /// <summary>A new data model, version 1, in its own folder.</summary>
    private string Model(string folder = "models")
    {
        var dir = Path.Combine(_root, folder) + Path.DirectorySeparatorChar;
        var data = Ok(_noIndex, "scaffold", "model", "--name", "Test model", "--provider", "Test", "--spec", File(ModelSpec), "--out", dir);
        return data.GetProperty("file").GetString()!;
    }

    private JsonElement Modify(string model, string spec, CliContext? context = null, params string[] more) =>
        Ok(context ?? _noIndex, ["modify", model, "--spec", File(spec), .. more]);

    private static XElement Load(string file) => XDocument.Load(file).Root!;

    private static string? Attr(XElement e, string name) => e.Attribute(name)?.Value;

    private static XElement Descriptor(XElement root, string id) =>
        root.Descendants("ERDataContainerDescriptor").Single(d => Attr(d, "ID.") == id);

    private static List<string> Names(XElement descriptor) =>
        descriptor.Descendants("ERDataContainerDescriptorItem").Select(i => Attr(i, "Name")!).ToList();

    private void ValidateOk(string file)
    {
        var data = Ok(_noIndex, "validate", file, "--aot", "off");
        Assert.True(data.GetProperty("valid").GetBoolean(), data.ToString());
        Assert.Equal(0, data.GetProperty("counts").GetProperty("warnings").GetInt32());
    }

    [Fact]
    public void Changes_are_written_as_the_next_version_with_the_same_ids()
    {
        var model = Model();
        var before = System.IO.File.ReadAllText(model);
        var data = Modify(model, """
            { "records": [
                { "name": "Invoice", "fields": [
                  { "name": "DeliveryTerms", "type": "string", "label": { "en-us": "Delivery terms", "sv": "Leveransvillkor" } },
                  { "name": "Charges", "type": "list", "of": "Charge" },
                  { "name": "Number", "type": "string" } ] },
                { "name": "Charge", "fields": [ { "name": "Value", "type": "real", "label": "@SYS1234" } ] } ],
              "enums": [ { "name": "Status", "values": [ "Cancelled" ] } ],
              "labels": { "Invoice/Amount": "Total amount" } }
            """);

        var file = data.GetProperty("file").GetString()!;
        Assert.Equal(_out, Path.GetDirectoryName(file));
        Assert.EndsWith(",2.xml", file, StringComparison.Ordinal);
        Assert.Equal(before, System.IO.File.ReadAllText(model));

        var (oldRoot, newRoot) = (Load(model), Load(file));
        Assert.Equal("2", Attr(newRoot, "Number"));
        Assert.Equal("1", Attr(newRoot, "VersionStatus"));
        Assert.Equal(Attr(oldRoot.Descendants("ERSolution").Single(), "ID."), Attr(newRoot.Descendants("ERSolution").Single(), "ID."));
        var oldModel = oldRoot.Descendants("ERDataModelVersion").Single();
        var newModel = newRoot.Descendants("ERDataModelVersion").Single();
        Assert.Equal(Attr(oldModel, "ID.")![..^2] + ",2", Attr(newModel, "ID."));
        Assert.Equal("2", Attr(newModel, "Number"));

        // Fields go in name order; an existing field with the same type is left alone.
        Assert.Equal(["Amount", "Charges", "Customer", "DeliveryTerms", "Number", "Status"], Names(Descriptor(newRoot, "Invoice")));
        Assert.Equal(["Open", "Closed", "Cancelled"], Names(Descriptor(newRoot, "Status")));
        Assert.Equal("Charge", Attr(Descriptor(newRoot, "Invoice").Descendants().Single(i => Attr(i, "Name") == "Charges"), "TypeDescriptor"));
        Assert.Equal("@SYS1234", Attr(Descriptor(newRoot, "Charge").Descendants("ERDataContainerDescriptorItem").Single(), "Label"));

        var labels = newRoot.Descendants("ERLabel").Select(l => $"{Attr(l, "LabelId")}|{Attr(l, "LanguageId")}|{Attr(l, "LabelValue")}").ToList();
        Assert.Contains("Invoice_DeliveryTerms|sv|Leveransvillkor", labels);
        Assert.Contains("Invoice_Amount_2|en-us|Total amount", labels);
        Assert.DoesNotContain(labels, l => l.StartsWith("Invoice_Amount|", StringComparison.Ordinal));

        var changes = data.GetProperty("changes").EnumerateArray().Select(c => c.GetProperty("change").GetString()).ToList();
        Assert.Equal(["addRecord", "addField", "addField", "addField", "addEnumValue", "setLabel"], changes);
        ValidateOk(file);
    }

    [Fact]
    public void Removing_a_field_removes_the_record_it_hosts_and_its_labels()
    {
        // A field made in the designer with its own record type carries IsTypeDescriptorHost.
        var model = Model();
        var doc = XDocument.Load(model);
        var customer = doc.Descendants("ERDataContainerDescriptorItem").Single(i => Attr(i, "Name") == "Customer");
        customer.SetAttributeValue("IsTypeDescriptorHost", "1");
        doc.Save(model);

        var data = Modify(model, """{ "remove": { "fields": [ "Invoice/Customer", "Invoice/Amount" ] } }""");
        var root = Load(data.GetProperty("file").GetString()!);
        Assert.DoesNotContain(root.Descendants("ERDataContainerDescriptor"), d => Attr(d, "ID.") == "Party");
        Assert.DoesNotContain(root.Descendants("ERLabel"), l => Attr(l, "LabelId") == "Invoice_Amount");
        Assert.Equal(["removeField", "removeField", "removeHostedRecord"],
            data.GetProperty("changes").EnumerateArray().Select(c => c.GetProperty("change").GetString()).ToList());
        ValidateOk(data.GetProperty("file").GetString()!);
    }

    [Theory]
    [InlineData("""{ "records": [ { "name": "Invoice", "fields": [ { "name": "Number", "type": "integer" } ] } ] }""", "MODIFY_TYPE_CHANGE")]
    [InlineData("""{ "remove": { "records": [ "Party" ] } }""", "MODIFY_IN_USE")]
    [InlineData("""{ "remove": { "fields": [ "Invoice/Nothing" ] } }""", "MODIFY_NOT_FOUND")]
    [InlineData("""{ "records": [ { "name": "Invoice", "fields": [ { "name": "X", "type": "enum", "of": "Party" } ] } ] }""", "MODIFY_WRONG_KIND")]
    [InlineData("""{ "records": [ { "name": "Invoice", "fields": [ { "name": "Number", "type": "string" } ] } ] }""", "NO_CHANGES")]
    [InlineData("""{ "remove": { "enumValues": [ "Status/Open", "Status/Closed" ] } }""", "MODIFY_EMPTY_ENUM")]
    [InlineData("""{ "rename": { } }""", "INVALID_SPEC")]
    [InlineData("""{ }""", "INVALID_SPEC")]
    public void Changes_that_break_the_model_are_refused_and_nothing_is_written(string spec, string code)
    {
        var model = Model();
        Assert.Equal(code, Fail(_noIndex, "modify", model, "--spec", File(spec)).Code);
        Assert.Empty(Directory.GetFiles(_out));
    }

    [Fact]
    public void A_dry_run_reports_the_changes_and_writes_nothing()
    {
        var data = Modify(Model(), """{ "enums": [ { "name": "Status", "values": [ "Cancelled" ] } ] }""", null, "--dry-run", "on");
        Assert.True(data.GetProperty("dryRun").GetBoolean());
        Assert.False(data.TryGetProperty("file", out var file) && file.ValueKind != JsonValueKind.Null);
        Assert.Equal(2, data.GetProperty("configuration").GetProperty("version").GetInt32());
        Assert.Empty(Directory.GetFiles(_out));
    }

    [Fact]
    public void The_version_can_be_set_higher_than_the_draft_that_D365_makes()
    {
        // Completing version 1 in D365 makes draft 2, so the import needs version 3 or higher.
        var model = Model();
        const string spec = """{ "enums": [ { "name": "Status", "values": [ "Cancelled" ] } ] }""";
        var data = Modify(model, spec, null, "--version", "4");
        var file = data.GetProperty("file").GetString()!;
        Assert.EndsWith(",4.xml", file, StringComparison.Ordinal);
        Assert.Equal(4, data.GetProperty("configuration").GetProperty("version").GetInt32());

        var root = Load(file);
        Assert.Equal("4", Attr(root, "Number"));
        Assert.Equal("4", Attr(root, "PublicVersionNumber"));
        // The component takes m+1, not the configuration's number: ER refuses a component number
        // at or above the number of a draft version.
        var component = root.Descendants("ERDataModelVersion").Single();
        Assert.Equal("2", Attr(component, "Number"));
        Assert.EndsWith(",2", Attr(component, "ID.")!, StringComparison.Ordinal);
        ValidateOk(file);
    }

    [Theory]
    [InlineData("1", "INVALID_VERSION")]
    [InlineData("0", "INVALID_ARGUMENT")]
    [InlineData("two", "INVALID_ARGUMENT")]
    [InlineData("-3", "INVALID_ARGUMENT")]
    public void A_version_that_is_not_higher_than_the_file_is_refused(string version, string code)
    {
        var model = Model();
        var spec = File("""{ "enums": [ { "name": "Status", "values": [ "Cancelled" ] } ] }""");
        Assert.Equal(code, Fail(_noIndex, "modify", model, "--spec", spec, "--version", version).Code);
        Assert.Empty(Directory.GetFiles(_out));
    }

    [Fact]
    public void Derived_models_and_other_components_are_refused()
    {
        var model = Model();
        var derived = Ok(_noIndex, "scaffold", "derive", "--from", model, "--name", "Derived model", "--provider", "Test")
            .GetProperty("file").GetString()!;
        var spec = File("""{ "enums": [ { "name": "Status", "values": [ "Cancelled" ] } ] }""");
        Assert.Equal("MODIFY_DERIVED", Fail(_noIndex, "modify", derived, "--spec", spec).Code);

        var format = Ok(_noIndex, "scaffold", "format", "--model", model, "--name", "Test format", "--provider", "Test")
            .GetProperty("file").GetString()!;
        Assert.Equal("MODIFY_NOT_SUPPORTED", Fail(_noIndex, "modify", format, "--spec", spec).Code);
        Assert.Equal("MISSING_ARGUMENT", Fail(_noIndex, "modify", model).Code);
        Assert.Equal("INVALID_ARGUMENT", Fail(_noIndex, "modify", model, "--spec", spec, "--dry-run", "yes").Code);
    }

    [Fact]
    public void The_index_gives_dependents_and_stops_a_change_to_an_old_version()
    {
        var model = Model("files");
        var format = Ok(_noIndex, "scaffold", "format", "--model", model, "--name", "Test format", "--provider", "Test",
            "--out", Path.Combine(_root, "files") + Path.DirectorySeparatorChar).GetProperty("file").GetString()!;
        var context = new CliContext(IndexPath: Path.Combine(_root, "index.sqlite"), OutputFolderPath: _out);
        Assert.True(CliApp.Run(["index", "add", Path.Combine(_root, "files")], context).Ok);

        var data = Modify(model, """{ "remove": { "fields": [ "Invoice/Number" ] } }""", context);
        var dependent = Assert.Single(data.GetProperty("dependents").EnumerateArray());
        Assert.Equal("Test format", dependent.GetProperty("configuration").GetProperty("name").GetString());
        Assert.Equal(Path.GetFullPath(format), dependent.GetProperty("configuration").GetProperty("file").GetString());
        Assert.All(dependent.GetProperty("uses").EnumerateArray(), u => Assert.Equal("Number", u.GetProperty("name").GetString()));
        Assert.NotEmpty(dependent.GetProperty("uses").EnumerateArray());

        // Version 2 is now in an indexed folder: version 1 is no longer the newest.
        System.IO.File.Move(data.GetProperty("file").GetString()!, Path.Combine(_root, "files", "v2.xml"));
        Assert.True(CliApp.Run(["index", "refresh"], context).Ok);
        Assert.Equal("MODIFY_NOT_NEWEST", Fail(context, "modify", model, "--spec", File("""{ "remove": { "fields": [ "Invoice/Amount" ] } }""")).Code);
    }

    [Fact]
    public void A_label_in_one_language_warns_about_the_others()
    {
        var model = Model();
        var first = Modify(model, """{ "labels": { "Invoice/Number": { "en-us": "Number", "sv": "Nummer" } } }""");
        var second = Modify(first.GetProperty("file").GetString()!, """{ "labels": { "Party/Name": "Name" } }""");
        var warning = Assert.Single(second.GetProperty("warnings").EnumerateArray()).GetString()!;
        Assert.Contains("Party_Name", warning, StringComparison.Ordinal);
        Assert.Contains("sv", warning, StringComparison.Ordinal);
        Assert.Equal(3, second.GetProperty("configuration").GetProperty("version").GetInt32());
    }
}
