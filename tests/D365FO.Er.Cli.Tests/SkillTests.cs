using System.Text.Json;
using System.Text.RegularExpressions;

namespace D365FO.Er.Cli.Tests;

/// <summary>
/// Keeps the Claude plugin (plugin/) in step with the CLI. The skill (plugin/skills/d365fo-er/SKILL.md)
/// must list exactly the commands that 'help' returns, and the plugin folder must hold only the
/// files that Anthropic's plugin directory accepts from a community plugin.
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
        var text = File.ReadAllText(Path.Combine(RepoRoot, "plugin", "skills", "d365fo-er", "SKILL.md"));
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
    public void Each_topic_skill_has_front_matter_and_is_in_the_routing_table()
    {
        var skills = Path.Combine(RepoRoot, "plugin", "skills");
        var entry = File.ReadAllText(Path.Combine(skills, "d365fo-er", "SKILL.md"));
        var topics = Directory.GetDirectories(skills).Select(Path.GetFileName).Where(n => n != "d365fo-er").ToList();
        Assert.NotEmpty(topics);
        foreach (var topic in topics)
        {
            var text = File.ReadAllText(Path.Combine(skills, topic!, "SKILL.md"));
            Assert.StartsWith("---\n", text.ReplaceLineEndings("\n"));
            Assert.Contains($"name: {topic}\n", text.ReplaceLineEndings("\n"));
            Assert.Contains("\ndescription: ", text.ReplaceLineEndings("\n"));
            Assert.Contains($"**{topic}**", entry);
        }

        // Every topic that a skill names exists.
        foreach (var file in Directory.GetFiles(skills, "SKILL.md", SearchOption.AllDirectories))
        {
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(file), @"\*\*(er-[a-z-]+)\*\*"))
            {
                Assert.True(Directory.Exists(Path.Combine(skills, m.Groups[1].Value)), $"{file} names {m.Groups[1].Value}, which does not exist.");
            }
        }
    }

    [Fact]
    public void Changelog_has_unreleased_and_the_current_version()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot, "CHANGELOG.md")).ReplaceLineEndings("\n");
        var version = typeof(CliApp).Assembly.GetName().Version!;
        var current = $"{version.Major}.{version.Minor}.{version.Build}";
        Assert.Contains("\n## [Unreleased]\n", text);
        Assert.Contains($"\n## [{current}] - ", text);
        Assert.True(text.IndexOf("## [Unreleased]", StringComparison.Ordinal) < text.IndexOf($"## [{current}]", StringComparison.Ordinal),
            "Unreleased must be above the newest version.");
        Assert.Contains($"\n[{current}]: https://github.com/paulnoakes/d365fo-er-cli/", text);
    }

    [Fact]
    public void Plugin_manifest_version_matches_cli_version()
    {
        var manifest = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(RepoRoot, "plugin", ".claude-plugin", "plugin.json"))).RootElement;
        var cli = JsonDocument.Parse(CliApp.Run(["version"]).ToJson()).RootElement;

        // The CLI version can carry a +commit suffix; compare the part before it.
        var cliVersion = cli.GetProperty("data").GetProperty("version").GetString()!.Split('+')[0];
        Assert.Equal(cliVersion, manifest.GetProperty("version").GetString());
    }

    [Fact]
    public void Plugin_folder_holds_only_files_the_plugin_directory_accepts()
    {
        // The directory refuses scripts, programs and build files from a community plugin:
        // only Markdown, JSON, the license and the icon belong in plugin/.
        var plugin = Path.Combine(RepoRoot, "plugin");
        var files = Directory.GetFiles(plugin, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(plugin, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.All(files, f => Assert.True(
            f is "LICENSE" or ".claude-plugin/icon.png" or ".claude-plugin/plugin.json" || f.EndsWith(".md", StringComparison.Ordinal),
            $"plugin/{f} is not a file that the plugin directory accepts. Keep code and build files outside plugin/."));
        Assert.Contains(".claude-plugin/icon.png", files);
    }
}
