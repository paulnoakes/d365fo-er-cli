using System.Text.Json;
using D365FO.Er.Cli.Tools;

namespace D365FO.Er.Cli.Tests;

/// <summary>
/// Tests 'd365fo-er doctor' with a fake d365fo, so the tests do not depend on what is
/// installed on the machine (CI has no d365fo).
/// </summary>
public class DoctorCommandTests
{
    private const string D365FoPath = @"C:\tools\d365fo.cmd";

    private const string VersionOk =
        """{"ok":true,"data":{"name":"d365fo","version":"0.5.0"}}""";

    private const string DoctorOk =
        """{"ok":true,"data":{"allOk":true,"hasWarnings":false,"checks":[{"name":"index db exists","ok":true,"severity":"ok"}]}}""";

    /// <summary>A fake d365fo: answers by the first argument.</summary>
    private sealed class FakeTools(string? path, Func<string, ToolResult> answer) : IToolRunner
    {
        public List<string> Calls { get; } = [];

        public string? Find(string name) => name == "d365fo" ? path : null;

        public ToolResult Run(string toolPath, IReadOnlyList<string> arguments, TimeSpan timeout)
        {
            Calls.Add(string.Join(' ', arguments));
            return answer(arguments[0]);
        }
    }

    private static ToolResult Out(string json, int exitCode = 0) => new(exitCode, json, "", TimedOut: false);

    private static FakeTools Healthy(string doctorJson = DoctorOk) =>
        new(D365FoPath, cmd => cmd == "version" ? Out(VersionOk) : Out(doctorJson));

    // An index path that does not exist, so the tests do not see the machine's index.
    private static string NoIndex => Path.Combine(Path.GetTempPath(), "d365fo-er-tests", Guid.NewGuid().ToString("N"), "index.sqlite");

    // The output folder is a folder that exists, so the tests do not see D365FO_ER_OUT.
    private static JsonElement Doctor(IToolRunner tools, string? indexPath = null, string? outputFolder = null) =>
        JsonDocument.Parse(CliApp.Run(["doctor"], new CliContext(tools, indexPath ?? NoIndex, outputFolder ?? Path.GetTempPath())).ToJson()).RootElement;

    /// <summary>Makes an index of the samples, so the index check passes.</summary>
    private static string SampleIndex()
    {
        var path = NoIndex;
        var result = CliApp.Run(["index", "add", Path.Combine(AppContext.BaseDirectory, "samples")], new CliContext(IndexPath: path));
        Assert.True(result.Ok);
        return path;
    }

    private static JsonElement Check(JsonElement json, string name) =>
        json.GetProperty("data").GetProperty("checks").EnumerateArray()
            .Single(c => c.GetProperty("name").GetString() == name);

    [Fact]
    public void All_checks_pass_when_d365fo_is_installed_and_healthy()
    {
        var tools = Healthy();
        var json = Doctor(tools, SampleIndex());

        Assert.True(json.GetProperty("ok").GetBoolean());
        Assert.True(json.GetProperty("data").GetProperty("healthy").GetBoolean());
        Assert.False(json.GetProperty("data").GetProperty("hasWarnings").GetBoolean());
        Assert.Equal(D365FoPath, Check(json, "d365fo.installed").GetProperty("detail").GetString());
        Assert.Equal("0.5.0", Check(json, "d365fo.version").GetProperty("detail").GetString());
        Assert.Equal("ok", Check(json, "d365fo.doctor").GetProperty("severity").GetString());
        Assert.Equal(["version --output json", "doctor --output json"], tools.Calls);
    }

    [Fact]
    public void Missing_index_is_a_warning_not_an_error()
    {
        var json = Doctor(Healthy());

        Assert.True(json.GetProperty("ok").GetBoolean());
        Assert.True(json.GetProperty("data").GetProperty("hasWarnings").GetBoolean());
        var index = Check(json, "index");
        Assert.Equal("warning", index.GetProperty("severity").GetString());
        Assert.Contains("index add", index.GetProperty("fix").GetString());
    }

    [Fact]
    public void Index_check_reports_the_configurations_in_the_index()
    {
        var detail = Check(Doctor(Healthy(), SampleIndex()), "index").GetProperty("detail").GetString();
        Assert.StartsWith("5 configurations from 1 folders", detail);
    }

    [Fact]
    public void Missing_d365fo_fails_with_a_fix_and_runs_nothing()
    {
        var tools = new FakeTools(null, _ => throw new InvalidOperationException("must not run"));
        var json = Doctor(tools);

        Assert.False(json.GetProperty("ok").GetBoolean());
        Assert.Equal("SETUP_INCOMPLETE", json.GetProperty("error").GetProperty("code").GetString());
        // A failed doctor still returns its checks, so the caller can see what to fix.
        var installed = Check(json, "d365fo.installed");
        Assert.Equal("error", installed.GetProperty("severity").GetString());
        Assert.Contains("d365fo-cli", installed.GetProperty("fix").GetString());
        Assert.Empty(tools.Calls);
    }

    [Fact]
    public void Failing_d365fo_doctor_names_the_failed_checks()
    {
        const string doctorFails =
            """{"ok":false,"data":{"allOk":false,"hasWarnings":false,"checks":[{"name":"index db exists","ok":false,"severity":"error"},{"name":"runtime","ok":true,"severity":"ok"}]}}""";
        var json = Doctor(Healthy(doctorFails));

        Assert.False(json.GetProperty("ok").GetBoolean());
        var doctor = Check(json, "d365fo.doctor");
        Assert.Equal("error", doctor.GetProperty("severity").GetString());
        Assert.Contains("index db exists", doctor.GetProperty("detail").GetString());
        Assert.DoesNotContain("runtime", doctor.GetProperty("detail").GetString());
    }

    [Fact]
    public void Warnings_from_d365fo_doctor_keep_the_setup_healthy()
    {
        const string doctorWarns =
            """{"ok":true,"data":{"allOk":true,"hasWarnings":true,"checks":[{"name":"index freshness","ok":true,"severity":"warning"}]}}""";
        var json = Doctor(Healthy(doctorWarns));

        Assert.True(json.GetProperty("ok").GetBoolean());
        Assert.True(json.GetProperty("data").GetProperty("hasWarnings").GetBoolean());
        Assert.Contains("index freshness", Check(json, "d365fo.doctor").GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("""{"ok":false,"error":{"code":"X","message":"broken"}}""")]
    public void Unusable_d365fo_output_is_an_error(string output)
    {
        var json = Doctor(new FakeTools(D365FoPath, _ => Out(output, exitCode: 1)));

        Assert.False(json.GetProperty("ok").GetBoolean());
        Assert.Equal("error", Check(json, "d365fo.version").GetProperty("severity").GetString());
        Assert.Equal("error", Check(json, "d365fo.doctor").GetProperty("severity").GetString());
    }

    [Fact]
    public void Timed_out_d365fo_is_an_error()
    {
        var json = Doctor(new FakeTools(D365FoPath, _ => new ToolResult(-1, "", "", TimedOut: true)));

        Assert.False(json.GetProperty("ok").GetBoolean());
        Assert.Contains("did not finish", Check(json, "d365fo.doctor").GetProperty("detail").GetString());
    }

    [Fact]
    public void Output_check_names_the_folder_that_scaffold_writes_to()
    {
        var folder = Path.GetTempPath();
        var check = Check(Doctor(Healthy(), SampleIndex(), folder), "output");

        Assert.Equal("ok", check.GetProperty("severity").GetString());
        Assert.Contains(folder, check.GetProperty("detail").GetString());
    }

    [Fact]
    public void Output_folder_that_does_not_exist_is_a_warning_not_an_error()
    {
        var folder = Path.Combine(Path.GetTempPath(), "d365fo-er-tests", Guid.NewGuid().ToString("N"), "out");
        var json = Doctor(Healthy(), SampleIndex(), folder);
        var check = Check(json, "output");

        Assert.True(json.GetProperty("data").GetProperty("healthy").GetBoolean());
        Assert.True(json.GetProperty("data").GetProperty("hasWarnings").GetBoolean());
        Assert.Equal("warning", check.GetProperty("severity").GetString());
        Assert.Contains("D365FO_ER_OUT", check.GetProperty("fix").GetString());
    }

    [Fact]
    public void Output_check_without_a_folder_says_the_current_folder()
    {
        var envelope = D365FO.Er.Cli.Doctor.Run("1.0.0", Healthy(), NoIndex, () => new OutputFolderSetting(null, "default"));
        var check = Check(JsonDocument.Parse(envelope.ToJson()).RootElement, "output");

        Assert.Equal("ok", check.GetProperty("severity").GetString());
        Assert.Contains("current folder", check.GetProperty("detail").GetString());
    }

    [Fact]
    public void Output_check_names_the_workspace_file()
    {
        var root = Path.Combine(Path.GetTempPath(), "d365fo-er-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "er"));
        File.WriteAllText(Path.Combine(root, Workspace.FileName), """{ "output": "er" }""");

        var envelope = D365FO.Er.Cli.Doctor.Run("1.0.0", Healthy(), NoIndex, () => Workspace.ResolveOutput(null, root));
        var detail = Check(JsonDocument.Parse(envelope.ToJson()).RootElement, "output").GetProperty("detail").GetString();

        Assert.Contains(Path.Combine(root, "er"), detail);
        Assert.Contains(Workspace.FileName, detail);
    }

    [Fact]
    public void Output_check_fails_for_a_broken_workspace_file()
    {
        var root = Path.Combine(Path.GetTempPath(), "d365fo-er-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, Workspace.FileName), "{ output: ");

        var json = JsonDocument.Parse(D365FO.Er.Cli.Doctor.Run("1.0.0", Healthy(), NoIndex, () => Workspace.ResolveOutput(null, root)).ToJson()).RootElement;

        Assert.False(json.GetProperty("ok").GetBoolean());
        Assert.Equal("error", Check(json, "output").GetProperty("severity").GetString());
    }
}
