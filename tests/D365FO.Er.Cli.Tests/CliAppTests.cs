using System.Text.Json;

namespace D365FO.Er.Cli.Tests;

/// <summary>
/// Checks the contract that agents depend on: the envelope shape,
/// the command name, and the error code for unknown commands.
/// </summary>
public class CliAppTests
{
    // Run the CLI and parse its JSON output, exactly as an agent would.
    private static JsonElement RunAndParse(params string[] args) =>
        JsonDocument.Parse(CliApp.Run(args).ToJson()).RootElement;

    [Fact]
    public void Version_returns_ok_envelope_with_name_and_version()
    {
        var json = RunAndParse("version");

        Assert.True(json.GetProperty("ok").GetBoolean());
        Assert.Equal("version", json.GetProperty("command").GetString());

        var data = json.GetProperty("data");
        Assert.Equal("d365fo-er", data.GetProperty("name").GetString());
        // The version comes from <Version> in Directory.Build.props (and the commit after '+').
        var expected = typeof(CliApp).Assembly.GetName().Version!.ToString(3);
        Assert.Matches(@"^\d+\.\d+\.\d+", expected);
        Assert.StartsWith(expected, data.GetProperty("version").GetString());
    }

    [Fact]
    public void No_arguments_shows_help()
    {
        var json = RunAndParse();

        Assert.True(json.GetProperty("ok").GetBoolean());
        Assert.Equal("help", json.GetProperty("command").GetString());
    }

    [Theory]
    [InlineData("help")]
    [InlineData("--help")]
    [InlineData("-h")]
    public void Help_aliases_all_list_the_version_command(string arg)
    {
        var commands = RunAndParse(arg).GetProperty("data").GetProperty("commands");

        Assert.Contains(commands.EnumerateArray(),
            c => c.GetProperty("name").GetString() == "version");
    }

    [Fact]
    public void Unknown_command_fails_with_error_code_and_no_data()
    {
        var json = RunAndParse("frobnicate");

        Assert.False(json.GetProperty("ok").GetBoolean());
        Assert.Equal("UNKNOWN_COMMAND", json.GetProperty("error").GetProperty("code").GetString());
        Assert.False(json.TryGetProperty("data", out _));
    }
}
