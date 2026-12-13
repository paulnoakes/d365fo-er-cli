using System.Text.Json;

namespace D365FO.Er.Cli.Tests;

/// <summary>
/// Tests the configuration index ('index', 'search', 'show') on a copy of the hand-made
/// samples, with an index file in a temporary folder.
/// </summary>
public sealed class IndexCommandTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "d365fo-er-tests", Guid.NewGuid().ToString("N"));
    private readonly string _exports;
    private readonly CliContext _context;

    public IndexCommandTests()
    {
        _exports = Path.Combine(_root, "exports");
        Directory.CreateDirectory(Path.Combine(_exports, "sub"));
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "samples"), "*.xml"))
        {
            // Put one file in a subfolder, to check that the scan is recursive.
            var target = Path.GetFileName(file) == "import-mapping.xml"
                ? Path.Combine(_exports, "sub", Path.GetFileName(file))
                : Path.Combine(_exports, Path.GetFileName(file));
            File.Copy(file, target);
        }

        _context = new CliContext(IndexPath: Path.Combine(_root, "index", "index.sqlite"));
    }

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

    private static string Code(JsonElement json) => json.GetProperty("error").GetProperty("code").GetString()!;

    private static string[] Names(JsonElement items) =>
        items.EnumerateArray().Select(i => i.GetProperty("name").GetString()!).ToArray();

    private static JsonElement Component(JsonElement show, string kind) =>
        show.GetProperty("components").EnumerateArray().Single(c => c.GetProperty("kind").GetString() == kind);

    [Fact]
    public void Commands_without_an_index_fail_with_index_not_found()
    {
        Assert.Equal("INDEX_NOT_FOUND", Code(Run("search", "x")));
        Assert.Equal("INDEX_NOT_FOUND", Code(Run("show", "x")));
        Assert.Equal("INDEX_NOT_FOUND", Code(Run("index", "refresh")));
        Assert.False(Ok("index", "status").GetProperty("exists").GetBoolean());
    }

    [Fact]
    public void Add_scans_the_folder_recursively_and_reports_problem_files()
    {
        var scan = Ok("index", "add", _exports);

        Assert.Equal(7, scan.GetProperty("filesFound").GetInt32());
        Assert.Equal(7, scan.GetProperty("added").GetInt32());
        Assert.Equal(1, scan.GetProperty("skipped").GetInt32());   // not-er.xml
        Assert.Equal(1, scan.GetProperty("errors").GetInt32());    // broken.xml
        var codes = scan.GetProperty("problems").EnumerateArray().Select(p => p.GetProperty("code").GetString()).Order();
        Assert.Equal(["INVALID_XML", "NOT_ER_CONFIGURATION"], codes);

        var status = Ok("index", "status");
        Assert.Equal(5, status.GetProperty("configurations").GetInt32());
        Assert.Single(status.GetProperty("folders").EnumerateArray());

        // A second add of the same folder reads nothing again.
        var again = Ok("index", "add", _exports);
        Assert.Equal(7, again.GetProperty("unchanged").GetInt32());
        Assert.Equal(0, again.GetProperty("added").GetInt32());
    }

    [Fact]
    public void Search_filters_by_text_kind_country_and_parent()
    {
        Ok("index", "add", _exports);

        Assert.Equal(5, Ok("search").GetProperty("total").GetInt32());
        Assert.Equal(
            ["Sample bank statement import", "Sample payment file", "Sample payment file (derived)"],
            Names(Ok("search", "--kind", "format").GetProperty("items")));
        Assert.Equal(["Sample payment file"], Names(Ok("search", "--country", "gb").GetProperty("items")));
        Assert.Equal(
            ["Sample bank statement import", "Sample import mapping", "Sample payment file"],
            Names(Ok("search", "--parent", "Sample payment model").GetProperty("items")));
        Assert.Equal(["Sample payment model"], Names(Ok("search", "a1000000-0000-4000-8000-000000000001").GetProperty("items")));

        var limited = Ok("search", "sample", "--limit", "2");
        Assert.Equal(5, limited.GetProperty("total").GetInt32());
        Assert.Equal(2, limited.GetProperty("returned").GetInt32());
    }

    [Fact]
    public void Show_resolves_parent_chain_children_and_base_component()
    {
        Ok("index", "add", _exports);

        var derived = Ok("show", "Sample payment file (derived)");
        var chain = derived.GetProperty("parentChain").EnumerateArray().ToArray();
        Assert.Equal(["Sample payment file", "Sample payment model"], chain.Select(c => c.GetProperty("name").GetString()));
        Assert.All(chain, c => Assert.Equal("exact", c.GetProperty("found").GetString()));

        var baseFormat = Component(derived, "Format").GetProperty("derivedFrom");
        Assert.Equal("exact", baseFormat.GetProperty("found").GetString());
        Assert.Equal("Sample payment file", baseFormat.GetProperty("configuration").GetProperty("name").GetString());
        Assert.EndsWith("format.xml", baseFormat.GetProperty("configuration").GetProperty("file").GetString());

        var format = Ok("show", "Sample payment file");
        Assert.Equal(1, format.GetProperty("children").GetProperty("count").GetInt32());
        Assert.Equal("exact", Component(format, "FormatMapping").GetProperty("format").GetProperty("found").GetString());
    }

    [Fact]
    public void Show_resolves_the_data_model_of_a_model_mapping()
    {
        Ok("index", "add", _exports);

        var model = Component(Ok("show", "Sample import mapping"), "ModelMapping").GetProperty("model");
        Assert.Equal("exact", model.GetProperty("found").GetString());
        Assert.Equal("Sample payment model", model.GetProperty("configuration").GetProperty("name").GetString());
        Assert.Equal("Import", model.GetProperty("root").GetString());
    }

    [Fact]
    public void Show_finds_by_guid_and_reports_ambiguous_and_missing_versions()
    {
        Ok("index", "add", _exports);

        Assert.Equal("Sample payment model",
            Ok("show", "a1000000-0000-4000-8000-000000000001").GetProperty("configuration").GetProperty("name").GetString());

        var ambiguous = Run("show", "sample");
        Assert.Equal("AMBIGUOUS", Code(ambiguous));
        Assert.Equal(5, ambiguous.GetProperty("data").GetProperty("candidates").GetArrayLength());

        Assert.Equal("VERSION_NOT_FOUND", Code(Run("show", "Sample payment model", "--version", "99")));
        Assert.Equal("NOT_FOUND", Code(Run("show", "no such configuration")));
    }

    [Fact]
    public void Refresh_picks_up_changed_and_deleted_files_and_remove_drops_the_folder()
    {
        Ok("index", "add", _exports);

        var changed = Path.Combine(_exports, "format.xml");
        File.AppendAllText(changed, "\n<!-- changed -->\n");
        File.SetLastWriteTimeUtc(changed, DateTime.UtcNow.AddMinutes(1));
        File.Delete(Path.Combine(_exports, "derived-format.xml"));

        var refresh = Ok("index", "refresh");
        Assert.Equal(1, refresh.GetProperty("updated").GetInt32());
        Assert.Equal(1, refresh.GetProperty("removed").GetInt32());
        Assert.Equal(4, Ok("index", "status").GetProperty("configurations").GetInt32());

        Ok("index", "remove", _exports);
        Assert.Equal(0, Ok("index", "status").GetProperty("configurations").GetInt32());
        Assert.Equal("FOLDER_NOT_IN_INDEX", Code(Run("index", "remove", _exports)));
    }

    [Theory]
    [InlineData(new[] { "index", "add" }, "MISSING_ARGUMENT")]
    [InlineData(new[] { "index", "add", "no-such-folder" }, "FOLDER_NOT_FOUND")]
    [InlineData(new[] { "index", "frobnicate" }, "UNKNOWN_COMMAND")]
    [InlineData(new[] { "search", "--limit", "x" }, "INVALID_ARGUMENT")]
    [InlineData(new[] { "search", "--kind" }, "INVALID_ARGUMENT")]
    [InlineData(new[] { "show" }, "MISSING_ARGUMENT")]
    [InlineData(new[] { "show", "x", "--version", "new" }, "INVALID_ARGUMENT")]
    public void Bad_arguments_fail_with_error_code(string[] args, string code)
    {
        Assert.Equal(code, Code(Run(args)));
    }
}
