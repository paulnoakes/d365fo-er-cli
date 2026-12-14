using System.Text.Json;
using D365FO.Er.Cli.Index;
using D365FO.Er.Cli.Tools;

namespace D365FO.Er.Cli;

/// <summary>One check that 'd365fo-er doctor' makes.</summary>
/// <param name="Severity">"ok", "warning" or "error".</param>
/// <param name="Fix">What to do when the check is not ok.</param>
public sealed record DoctorCheck(string Name, bool Ok, string Severity, string? Detail, string? Fix = null);

/// <summary>
/// Checks the setup that d365fo-er needs: the CLI itself and d365fo-cli, which it
/// depends on to look up AOT names (tables, classes, enums).
/// </summary>
public static class Doctor
{
    private static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DoctorTimeout = TimeSpan.FromSeconds(120);

    private const string InstallD365Fo =
        "Install d365fo-cli and build its index: see https://github.com/dynamics365ninja/d365fo-cli. Then run 'd365fo doctor'.";

    public static Envelope Run(string cliVersion, IToolRunner tools, string indexPath, Func<OutputFolderSetting>? output = null)
    {
        var checks = new List<DoctorCheck>
        {
            new("d365fo-er", true, "ok", $"{cliVersion} on .NET {Environment.Version}"),
        };

        var path = tools.Find("d365fo");
        if (path is null)
        {
            checks.Add(new DoctorCheck("d365fo.installed", false, "error",
                "'d365fo' was not found on PATH. d365fo-er needs it to check AOT names in ER data sources.",
                InstallD365Fo));
        }
        else
        {
            checks.Add(new DoctorCheck("d365fo.installed", true, "ok", path));
            checks.Add(VersionCheck(tools, path));
            checks.AddRange(D365FoDoctorChecks(tools, path));
        }

        checks.Add(IndexCheck(indexPath));
        checks.Add(OutputCheck(output ?? (() => new OutputFolderSetting(null, "default"))));

        var healthy = checks.All(c => c.Severity != "error");
        var data = new
        {
            healthy,
            hasWarnings = checks.Any(c => c.Severity == "warning"),
            checks,
        };

        if (healthy)
        {
            return Envelope.Success("doctor", data);
        }

        var failed = string.Join(", ", checks.Where(c => c.Severity == "error").Select(c => c.Name));
        return new Envelope(false, "doctor", data,
            new EnvelopeError("SETUP_INCOMPLETE", $"The setup is not complete. Failed checks: {failed}. See data.checks for how to fix them."));
    }

    /// <summary>
    /// Where 'scaffold' writes when there is no --out. A folder that does not exist is a
    /// warning (the first scaffold creates it); a workspace file that cannot be used is an error.
    /// </summary>
    private static DoctorCheck OutputCheck(Func<OutputFolderSetting> resolve)
    {
        OutputFolderSetting setting;
        try
        {
            setting = resolve();
        }
        catch (WorkspaceException ex)
        {
            return new DoctorCheck("output", false, "error", ex.Message,
                $"Correct the file. It holds a JSON object such as {{ \"output\": \"er\" }}; a relative path is relative to the file's folder.");
        }

        var from = setting.Source switch
        {
            "environment" => $" (from {Workspace.OutputFolderVariable}{(setting.WorkspaceFile is null ? "" : $", which wins over '{setting.WorkspaceFile}'")})",
            "workspace" => $" (from '{setting.WorkspaceFile}')",
            _ => "",
        };

        if (setting.Folder is null)
        {
            var none = setting.WorkspaceFile is null
                ? $"There is no {Workspace.FileName} in this folder or a parent folder, and {Workspace.OutputFolderVariable} is not set"
                : $"'{setting.WorkspaceFile}' sets no output folder, and {Workspace.OutputFolderVariable} is not set";
            return new DoctorCheck("output", true, "ok", $"{none}: 'scaffold' writes to the current folder when there is no --out.");
        }

        return Directory.Exists(setting.Folder)
            ? new DoctorCheck("output", true, "ok", $"'scaffold' writes to '{setting.Folder}'{from} when there is no --out.")
            : new DoctorCheck("output", true, "warning",
                $"'scaffold' writes to '{setting.Folder}'{from} when there is no --out, but that folder does not exist.",
                $"The first 'scaffold' creates it. If the path is wrong, change {Workspace.OutputFolderVariable} or the 'output' in {Workspace.FileName}.");
    }

    /// <summary>
    /// The configuration index is optional ('info' works without it), so a missing index
    /// or a missing folder is a warning. An index that cannot be opened is an error.
    /// </summary>
    private static DoctorCheck IndexCheck(string indexPath)
    {
        const string add = "Run 'd365fo-er index add <folder>' for each folder of ER exports.";
        try
        {
            using var index = ConfigurationIndex.Open(indexPath, create: false);
            if (index is null)
            {
                return new DoctorCheck("index", true, "warning",
                    $"There is no configuration index at '{indexPath}'. 'search' and 'show' need one.", add);
            }

            var folders = index.Folders();
            var missing = folders.Where(f => !Directory.Exists(f.Path)).Select(f => f.Path).ToList();
            var count = Convert.ToInt32(index.Scalar("SELECT count(DISTINCT solution_id) FROM configurations"));
            var detail = $"{count} configurations from {folders.Count} folders in '{indexPath}'.";

            if (folders.Count == 0)
            {
                return new DoctorCheck("index", true, "warning", $"The index at '{indexPath}' has no folders.", add);
            }

            return missing.Count > 0
                ? new DoctorCheck("index", true, "warning", $"{detail} Folders that do not exist: {string.Join(", ", missing)}.",
                    "Run 'd365fo-er index remove <folder>' for a folder that has moved, then 'index add' its new place.")
                : new DoctorCheck("index", true, "ok", detail);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        {
            return new DoctorCheck("index", false, "error", $"The index at '{indexPath}' cannot be opened: {ex.Message}",
                "Delete the index file, then run 'd365fo-er index add <folder>' again.");
        }
    }

    private static DoctorCheck VersionCheck(IToolRunner tools, string path)
    {
        var (data, problem) = RunJson(tools, path, ["version", "--output", "json"], VersionTimeout);
        if (data is null)
        {
            return new DoctorCheck("d365fo.version", false, "error", problem, InstallD365Fo);
        }

        var version = data.Value.TryGetProperty("version", out var v) ? v.GetString() : null;
        return new DoctorCheck("d365fo.version", true, "ok", version ?? "unknown");
    }

    private static IEnumerable<DoctorCheck> D365FoDoctorChecks(IToolRunner tools, string path)
    {
        var (data, problem) = RunJson(tools, path, ["doctor", "--output", "json"], DoctorTimeout);
        if (data is null)
        {
            yield return new DoctorCheck("d365fo.doctor", false, "error", problem, "Run 'd365fo doctor' and fix what it reports.");
            yield break;
        }

        var allOk = data.Value.TryGetProperty("allOk", out var a) && a.ValueKind == JsonValueKind.True;
        var hasWarnings = data.Value.TryGetProperty("hasWarnings", out var w) && w.ValueKind == JsonValueKind.True;

        var failing = new List<string>();
        var warnings = new List<string>();
        if (data.Value.TryGetProperty("checks", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var check in list.EnumerateArray())
            {
                var name = check.TryGetProperty("name", out var n) ? n.GetString() ?? "?" : "?";
                var severity = check.TryGetProperty("severity", out var s) ? s.GetString() : null;
                var ok = check.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
                if (!ok || severity == "error")
                {
                    failing.Add(name);
                }
                else if (severity == "warning")
                {
                    warnings.Add(name);
                }
            }
        }

        if (!allOk)
        {
            var detail = failing.Count > 0 ? $"Failed: {string.Join(", ", failing)}." : "d365fo doctor reports a problem.";
            yield return new DoctorCheck("d365fo.doctor", false, "error", detail, "Run 'd365fo doctor' and fix what it reports.");
        }
        else if (hasWarnings || warnings.Count > 0)
        {
            yield return new DoctorCheck("d365fo.doctor", true, "warning",
                $"Warnings: {string.Join(", ", warnings)}.", "Run 'd365fo doctor' to see the warnings.");
        }
        else
        {
            yield return new DoctorCheck("d365fo.doctor", true, "ok", "All d365fo checks pass.");
        }
    }

    /// <summary>Runs d365fo and returns the 'data' of its JSON envelope, or a problem.</summary>
    private static (JsonElement? Data, string? Problem) RunJson(
        IToolRunner tools, string path, string[] arguments, TimeSpan timeout)
    {
        var command = $"d365fo {string.Join(' ', arguments)}";
        ToolResult result;
        try
        {
            result = tools.Run(path, arguments, timeout);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return (null, $"'{command}' could not start: {ex.Message}");
        }

        if (result.TimedOut)
        {
            return (null, $"'{command}' did not finish in {timeout.TotalSeconds:0} seconds.");
        }

        try
        {
            using var json = JsonDocument.Parse(result.StandardOutput);
            var root = json.RootElement;
            // Use 'data' whenever it is there: a failing 'd365fo doctor' can set ok to
            // false and still list its checks, and those say what to fix.
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                return (null, $"'{command}' failed (exit code {result.ExitCode}): {Shorten(result.StandardOutput + result.StandardError)}");
            }

            return (data.Clone(), null);
        }
        catch (JsonException)
        {
            return (null, $"'{command}' did not return JSON (exit code {result.ExitCode}): {Shorten(result.StandardOutput + result.StandardError)}");
        }
    }

    private static string Shorten(string text)
    {
        text = text.Trim();
        return text.Length <= 300 ? text : text[..300] + "…";
    }
}
