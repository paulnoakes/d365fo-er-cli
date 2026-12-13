using System.Text.Json;
using System.Text.RegularExpressions;

namespace D365FO.Er.Cli.Tests;

/// <summary>
/// Keeps the Claude skill (skills/d365fo-er/SKILL.md) in step with the CLI:
/// the skill's command table must list exactly the commands that 'help' returns.
/// </summary>
public partial class SkillTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "d365fo-er-cli.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName
            ?? throw new InvalidOperationException("Could not find the repository root (d365fo-er-cli.slnx).");
    }

    // Matches a table row such as: | `d365fo-er version` | Show the CLI version. |
    // or, with arguments:           | `d365fo-er info <file>` | ... |
    [GeneratedRegex(@"^\|\s*`d365fo-er (?<name>[\w-]+)[^`]*`\s*\|", RegexOptions.Multiline)]
    private static partial Regex CommandRow();

    private static string[] SkillCommands()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot, "skills", "d365fo-er", "SKILL.md"));
        var start = text.IndexOf("<!-- commands:start -->", StringComparison.Ordinal);
        var end = text.IndexOf("<!-- commands:end -->", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "SKILL.md must have a commands:start / commands:end block.");

        return CommandRow().Matches(text[start..end])
            .Select(m => m.Groups["name"].Value)
            .Order()
            .ToArray();
    }

    private static string[] HelpCommands()
    {
        var json = JsonDocument.Parse(CliApp.Run(["help"]).ToJson()).RootElement;
        return json.GetProperty("data").GetProperty("commands").EnumerateArray()
            .Select(c => c.GetProperty("name").GetString()!)
            .Order()
            .ToArray();
    }

    [Fact]
    public void Skill_command_table_matches_help()
    {
        Assert.Equal(HelpCommands(), SkillCommands());
    }

    [Fact]
    public void Plugin_manifest_version_matches_cli_version()
    {
        var manifest = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(RepoRoot, ".claude-plugin", "plugin.json"))).RootElement;
        var cli = JsonDocument.Parse(CliApp.Run(["version"]).ToJson()).RootElement;

        // The CLI version can carry a +commit suffix; compare the part before it.
        var cliVersion = cli.GetProperty("data").GetProperty("version").GetString()!.Split('+')[0];
        Assert.Equal(cliVersion, manifest.GetProperty("version").GetString());
    }
}
