using System.Text.Json;

namespace D365FO.Er.Cli.Tests;

/// <summary>Tests 'decompile' on the hand-made samples.</summary>
public sealed class DecompileCommandTests
{
    private static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "samples", name);

    // An index path that does not exist, so the tests never open the machine's own index.
    private static readonly CliContext NoIndex =
        new(IndexPath: Path.Combine(Path.GetTempPath(), "d365fo-er-tests", "no-index", Guid.NewGuid().ToString("N") + ".sqlite"));

    private static JsonElement Run(params string[] args) =>
        JsonDocument.Parse(CliApp.Run(args, NoIndex).ToJson()).RootElement;

    private static JsonElement Ok(params string[] args)
    {
        var json = Run(args);
        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        return json.GetProperty("data");
    }

    private static JsonElement Content(JsonElement data, string kind) =>
        data.GetProperty("components").EnumerateArray()
            .Single(c => c.GetProperty("kind").GetString() == kind).GetProperty("content");

    private static JsonElement Find(JsonElement nodes, params string[] path)
    {
        var node = nodes.EnumerateArray().Single(n => n.GetProperty("name").GetString() == path[0]);
        return path.Length == 1 ? node : Find(node.GetProperty("children"), path[1..]);
    }

    private static string? Text(JsonElement e, string property) =>
        e.TryGetProperty(property, out var value) ? value.GetString() : null;

    [Fact]
    public void Data_model_shows_records_fields_enum_values_and_label_text()
    {
        var records = Content(Ok("decompile", Sample("data-model.xml")), "DataModel").GetProperty("records").EnumerateArray().ToArray();

        Assert.Equal(["Payments", "Line", "LineStatus", "Import"], records.Select(r => Text(r, "name")));
        Assert.True(records[0].GetProperty("root").GetBoolean());

        var amount = records[1].GetProperty("fields")[0];
        Assert.Equal("Real", Text(amount, "type"));
        Assert.Equal("Line amount", Text(amount, "label"));
        Assert.Equal("Record list", Text(records[0].GetProperty("fields")[0], "type"));

        var status = records[2];
        Assert.True(status.GetProperty("enum").GetBoolean());
        Assert.Equal(["Open", "Closed"], status.GetProperty("values").EnumerateArray().Select(v => Text(v, "name")));
        Assert.Equal("Open", Text(status.GetProperty("values")[0], "label"));
    }

    [Fact]
    public void Labels_use_the_language_and_fall_back_to_en_us()
    {
        var records = Content(Ok("decompile", Sample("data-model.xml"), "--language", "de"), "DataModel").GetProperty("records");

        Assert.Equal("Zeilenbetrag", Text(records[1].GetProperty("fields")[0], "label"));
        var labels = Ok("decompile", Sample("data-model.xml"), "--language", "de").GetProperty("labels");
        Assert.Equal("Zeilenbetrag", Text(labels, "LineAmount"));
        Assert.Equal("Open", Text(labels, "Open"));
        Assert.Equal("Open", Text(records[2].GetProperty("values")[0], "label"));
    }

    [Fact]
    public void Labels_of_parent_configurations_come_from_the_index()
    {
        var root = Path.Combine(Path.GetTempPath(), "d365fo-er-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var context = new CliContext(IndexPath: Path.Combine(root, "index.sqlite"));
            JsonElement Decompile() => JsonDocument.Parse(CliApp.Run(["decompile", Sample("format.xml")], context).ToJson())
                .RootElement.GetProperty("data");
            JsonElement Amount(JsonElement data) => Find(Content(data, "Format").GetProperty("elements"), "Zip", "Payments", "Lines", "Amount");

            // No index: the label of the parent (the data model) stays a reference.
            var without = Decompile();
            Assert.Equal("@GER_LABEL:LineAmount", Text(Amount(without), "label"));
            Assert.Contains("no configuration index", Text(without.GetProperty("labelsFrom"), "note"));

            Assert.True(CliApp.Run(["index", "add", Path.Combine(AppContext.BaseDirectory, "samples")], context).Ok);
            var with = Decompile();
            Assert.Equal("Line amount", Text(Amount(with), "label"));
            var source = Assert.Single(with.GetProperty("labelsFrom").EnumerateArray());
            Assert.True(source.GetProperty("found").GetBoolean());
            Assert.Equal(2, source.GetProperty("added").GetInt32());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Format_elements_carry_their_properties_and_bindings()
    {
        var data = Ok("decompile", Sample("format.xml"));
        var format = Content(data, "Format");
        Assert.Equal(7, format.GetProperty("elementCount").GetInt32());

        var elements = format.GetProperty("elements");
        var payments = Find(elements, "Zip", "Payments");
        Assert.Equal("FileComponent", Text(payments, "kind"));
        Assert.Equal("windows-1252", Text(payments.GetProperty("properties"), "Encoding"));
        Assert.StartsWith("CONCATENATE(\"PAY_\"", Text(payments.GetProperty("bindings"), "FileName"));

        var lines = Find(elements, "Zip", "Payments", "Lines");
        Assert.Equal("CR LF", Text(lines.GetProperty("properties"), "DelimiterType"));

        var amount = Find(elements, "Zip", "Payments", "Lines", "Amount");
        Assert.Equal("model.Lines.Amount", Text(amount, "binding"));
        var rule = amount.GetProperty("bindings").GetProperty("Validation")[0];
        Assert.Equal("model.Lines.Amount > 0", Text(rule, "condition"));
        Assert.Equal("\"The amount must be more than 0\"", Text(rule, "message"));

        var letter = Find(elements, "Zip", "Letter");
        Assert.Equal("Letter.docx", Text(letter.GetProperty("properties"), "template"));
        Assert.Equal("NOT(ISEMPTY(model.Lines))", Text(letter.GetProperty("bindings"), "Enabled"));
        Assert.Equal("ExcelPictureComponent", Text(Find(elements, "Zip", "Letter", "Logo"), "kind"));

        // Decompile shows every binding, also Enabled = false, which the index leaves out.
        Assert.Equal("false", Text(Find(elements, "Zip", "Letter", "Total").GetProperty("bindings"), "Enabled"));

        var mapping = Content(data, "FormatMapping");
        Assert.True(mapping.GetProperty("bindingsOnFormat").GetBoolean());
        Assert.False(mapping.TryGetProperty("bindings", out _));
    }

    [Fact]
    public void Data_sources_become_a_tree_also_when_a_child_comes_first()
    {
        var sources = Content(Ok("decompile", Sample("format.xml")), "FormatMapping").GetProperty("dataSources");

        Assert.Equal(["model", "Vendors"], sources.EnumerateArray().Select(s => Text(s, "name")));
        var total = Find(sources, "model", "$Total");
        Assert.Equal("ModelExpressionItem", Text(total, "kind"));
        Assert.StartsWith("SUMIF(", Text(total, "formula"));
        Assert.Equal("VendTable", Text(Find(sources, "Vendors").GetProperty("properties"), "Table"));
    }

    [Fact]
    public void Model_mapping_shows_model_direction_and_root()
    {
        var mapping = Content(Ok("decompile", Sample("import-mapping.xml")), "ModelMapping");

        Assert.Equal("To destination", Text(mapping, "direction"));
        Assert.Equal("Import", Text(mapping, "root"));
        Assert.Equal("Sample payment model", Text(mapping.GetProperty("model"), "name"));
    }

    [Fact]
    public void Derived_component_shows_its_delta_with_element_paths()
    {
        var format = Ok("decompile", Sample("derived-format.xml")).GetProperty("components")[0];

        Assert.Equal(["Xml", "Json"], format.GetProperty("content").GetProperty("elements").EnumerateArray().Select(e => Text(e, "name")));
        var delta = format.GetProperty("delta");
        Assert.Equal(1, delta.GetProperty("count").GetInt32());
        var operation = delta.GetProperty("operations")[0];
        Assert.Equal("Modify", Text(operation, "operation"));
        Assert.Equal("Xml", Text(operation, "object"));
        Assert.Equal("parmName", Text(operation, "properties"));
    }

    [Fact]
    public void Path_component_depth_and_max_nodes_limit_the_output()
    {
        var one = Ok("decompile", Sample("format.xml"), "--path", "Zip/Payments/Lines");
        var elements = Content(one, "Format").GetProperty("elements");
        Assert.Equal("Lines", Text(Assert.Single(elements.EnumerateArray()), "name"));

        var formatOnly = Ok("decompile", Sample("format.xml"), "--component", "format").GetProperty("components");
        Assert.Equal("Format", Text(Assert.Single(formatOnly.EnumerateArray()), "kind"));

        var shallow = Ok("decompile", Sample("format.xml"), "--component", "Format", "--depth", "2");
        var payments = Find(Content(shallow, "Format").GetProperty("elements"), "Zip", "Payments");
        Assert.Equal(1, payments.GetProperty("childCount").GetInt32());
        Assert.Equal(4, shallow.GetProperty("limits").GetProperty("omittedNodes").GetInt32());   // Lines, Amount, Total, Logo

        var few = Ok("decompile", Sample("format.xml"), "--component", "Format", "--max-nodes", "2");
        Assert.Equal(5, few.GetProperty("limits").GetProperty("omittedNodes").GetInt32());
    }

    [Theory]
    [InlineData(new[] { "decompile" }, "MISSING_ARGUMENT")]
    [InlineData(new[] { "decompile", "no-such-file.xml" }, "FILE_NOT_FOUND")]
    [InlineData(new[] { "decompile", "samples/broken.xml" }, "INVALID_XML")]
    [InlineData(new[] { "decompile", "samples/not-er.xml" }, "NOT_ER_CONFIGURATION")]
    [InlineData(new[] { "decompile", "samples/format.xml", "--path", "Zip/Nothing" }, "PATH_NOT_FOUND")]
    [InlineData(new[] { "decompile", "samples/format.xml", "--component", "DataModel" }, "COMPONENT_NOT_FOUND")]
    [InlineData(new[] { "decompile", "samples/format.xml", "--depth", "0" }, "INVALID_ARGUMENT")]
    public void Bad_input_fails_with_error_code(string[] args, string code)
    {
        // Relative sample paths are under the test output folder.
        args = args.Select(a => a.StartsWith("samples/", StringComparison.Ordinal) ? Path.Combine(AppContext.BaseDirectory, a) : a).ToArray();
        Assert.Equal(code, Run(args).GetProperty("error").GetProperty("code").GetString());
    }
}
