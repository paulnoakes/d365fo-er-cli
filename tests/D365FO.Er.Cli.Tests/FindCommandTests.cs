using System.Text.Json;
using D365FO.Er.Cli.Configurations;

namespace D365FO.Er.Cli.Tests;

/// <summary>
/// Tests the content reader and 'find' on the hand-made samples, with an index file in a
/// temporary folder.
/// </summary>
public sealed class FindCommandTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "d365fo-er-tests", Guid.NewGuid().ToString("N"));
    private readonly string _exports;
    private readonly CliContext _context;

    public FindCommandTests()
    {
        _exports = Path.Combine(_root, "exports");
        Directory.CreateDirectory(_exports);
        foreach (var file in Directory.GetFiles(Samples, "*.xml"))
        {
            File.Copy(file, Path.Combine(_exports, Path.GetFileName(file)));
        }

        _context = new CliContext(IndexPath: Path.Combine(_root, "index.sqlite"));
    }

    private static string Samples => Path.Combine(AppContext.BaseDirectory, "samples");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary folder is not a test failure.
        }
    }

    private JsonElement Run(params string[] args) =>
        JsonDocument.Parse(CliApp.Run(args, _context).ToJson()).RootElement;

    private JsonElement Ok(params string[] args)
    {
        var json = Run(args);
        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        return json.GetProperty("data");
    }

    private JsonElement[] Items(params string[] args)
    {
        Ok("index", "add", _exports);
        return Ok(args).GetProperty("items").EnumerateArray().ToArray();
    }

    // ------------------------------------------------------------------ reader

    [Fact]
    public void Reader_reads_model_fields_with_type_names()
    {
        var fields = ContentReader.Read(Path.Combine(Samples, "data-model.xml")).Single().Fields;

        Assert.Equal(
            ["Payments/Lines: Record list Line", "Payments/FileName: String ", "Line/Amount: Real ", "Line/Status: Enum LineStatus",
             "LineStatus/Open: EnumValue ", "LineStatus/Closed: EnumValue "],
            fields.Select(f => $"{f.Record}/{f.Name}: {f.Type} {f.TypeDescriptor}"));
        Assert.True(fields[0].RecordIsRoot);
        Assert.False(fields[2].RecordIsRoot);
    }

    [Fact]
    public void Reader_gives_elements_paths_and_bindings_their_element_path()
    {
        var content = ContentReader.Read(Path.Combine(Samples, "format.xml"));
        var format = content[0];
        var mapping = content[1];

        Assert.Equal(["Zip", "Zip/Payments", "Zip/Payments/Lines", "Zip/Payments/Lines/Amount", "Zip/Letter", "Zip/Letter/Total", "Zip/Letter/Logo"],
            format.Elements.Select(e => e.Path));
        Assert.Equal("ExcelCell", format.Elements[^2].Kind);
        Assert.Equal("ExcelPictureComponent", format.Elements[^1].Kind);
        Assert.Equal(4, format.Elements[^1].Parent);

        // The Enabled = false binding is left out.
        Assert.Equal(
            ["Zip/Payments/Lines/Amount|", "Zip/Payments|FileName", "Zip/Letter|Enabled", "Zip/Letter/Total|", "Zip/Payments/Lines/Amount|Validation"],
            mapping.Bindings.Select(b => $"{b.Target}|{b.Property}"));

        Assert.Equal(["model/$Total|ModelExpressionItem|", "model|Model|Payments", "Vendors|Table|VendTable"],
            mapping.DataSources.Select(d => $"{d.Path}|{d.Kind}|{d.Target}"));
    }

    [Fact]
    public void Reader_skips_delta_and_matches_element_names_in_any_case()
    {
        var format = ContentReader.Read(Path.Combine(Samples, "derived-format.xml")).Single();

        Assert.Equal(["Xml", "Xml/Document", "Json", "Json/Root"], format.Elements.Select(e => e.Path));
    }

    [Theory]
    [InlineData("IF(A, B, C)", new[] { "IF" })]
    [InlineData("concatenate(\"IF(\", 'model'.x)", new[] { "CONCATENATE" })]
    [InlineData("model.$Calc(1) + Table.find(2)", new string[0])]
    [InlineData("NOT(ISEMPTY(FILTER(a, b)))", new[] { "NOT", "ISEMPTY", "FILTER" })]
    public void Functions_are_calls_outside_text_and_not_methods(string formula, string[] expected)
    {
        Assert.Equal(expected, ContentReader.Functions(formula));
    }

    // ------------------------------------------------------------------ find

    [Fact]
    public void Find_field_searches_names_and_record_slash_field()
    {
        var fields = Items("find", "field", "Amount");
        Assert.Equal("Sample payment model", Assert.Single(fields).GetProperty("configuration").GetProperty("name").GetString());

        Assert.Single(Items("find", "field", "Line/Stat"));
        Assert.Equal("FileName", Assert.Single(Items("find", "field", "a", "--kind", "String"))
            .GetProperty("field").GetProperty("field").GetString());
    }

    [Fact]
    public void Find_element_returns_the_path_from_the_format_root()
    {
        var element = Assert.Single(Items("find", "element", "Total")).GetProperty("element");

        Assert.Equal("Zip/Letter/Total", element.GetProperty("path").GetString());
        Assert.Equal("ExcelCell", element.GetProperty("kind").GetString());
        Assert.Empty(Items("find", "element", "Total", "--kind", "XMLElement"));
        Assert.Equal("Json/Root", Assert.Single(Items("find", "element", "Root", "--kind", "JSONObject"))
            .GetProperty("element").GetProperty("path").GetString());
    }

    [Fact]
    public void Find_datasource_searches_paths_and_tables()
    {
        var table = Assert.Single(Items("find", "datasource", "VendTable"));
        Assert.Equal("Table", table.GetProperty("dataSource").GetProperty("kind").GetString());
        Assert.Equal("Sample payment file", table.GetProperty("configuration").GetProperty("name").GetString());
        Assert.Equal(3, Items("find", "datasource", "--in", "Sample payment file").Length);
    }

    [Fact]
    public void Find_formula_searches_bindings_and_calculated_fields()
    {
        var formulas = Items("find", "formula", "model.Lines");
        Assert.Equal(3, formulas.Length);   // the binding, the Enabled binding and $Total
        Assert.Contains(formulas, f => f.GetProperty("formula").GetProperty("source").GetString() == "datasource");
        Assert.Empty(Items("find", "formula", "false"));
    }

    [Fact]
    public void Find_function_lists_functions_and_gives_examples()
    {
        Ok("index", "add", _exports);
        var all = Ok("find", "function").GetProperty("items").EnumerateArray()
            .Select(f => f.GetProperty("function").GetString()).Order();
        Assert.Equal(["CONCATENATE", "DATEFORMAT", "ISEMPTY", "NOT", "SESSIONTODAY", "SUMIF"], all);

        var dateFormat = Ok("find", "function", "dateformat");
        Assert.Equal("DATEFORMAT", dateFormat.GetProperty("function").GetString());
        var item = Assert.Single(dateFormat.GetProperty("items").EnumerateArray());
        Assert.Equal(1, item.GetProperty("uses").GetInt32());
        Assert.Contains("DATEFORMAT(SESSIONTODAY()", item.GetProperty("example").GetString());
    }

    [Fact]
    public void Show_counts_the_content_that_find_can_search()
    {
        Ok("index", "add", _exports);
        var mapping = Ok("show", "Sample payment file").GetProperty("components").EnumerateArray()
            .Single(c => c.GetProperty("kind").GetString() == "FormatMapping").GetProperty("content");

        Assert.Equal(5, mapping.GetProperty("bindings").GetInt32());
        Assert.Equal(3, mapping.GetProperty("dataSources").GetInt32());
    }

    [Fact]
    public void An_index_from_an_older_schema_is_rebuilt_when_opened()
    {
        Ok("index", "add", _exports);
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_context.IndexPath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 1;";
            command.ExecuteNonQuery();
        }

        // The folders are kept and read again, so the content is back at once.
        Assert.Single(Ok("find", "datasource", "VendTable").GetProperty("items").EnumerateArray());
        Assert.Equal(5, Ok("index", "status").GetProperty("configurations").GetInt32());
    }

    [Theory]
    [InlineData(new[] { "find" }, "MISSING_ARGUMENT")]
    [InlineData(new[] { "find", "nothing", "x" }, "INVALID_ARGUMENT")]
    [InlineData(new[] { "find", "field" }, "MISSING_ARGUMENT")]
    [InlineData(new[] { "find", "field", "x", "--limit", "0" }, "INVALID_ARGUMENT")]
    [InlineData(new[] { "find", "field", "x" }, "INDEX_NOT_FOUND")]
    public void Bad_arguments_fail_with_error_code(string[] args, string code)
    {
        Assert.Equal(code, Run(args).GetProperty("error").GetProperty("code").GetString());
    }
}
