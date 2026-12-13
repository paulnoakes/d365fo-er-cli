using System.Diagnostics;
using System.Text;

namespace D365FO.Er.Cli.Tools;

/// <summary>The result of running an external tool.</summary>
public sealed record ToolResult(int ExitCode, string StandardOutput, string StandardError, bool TimedOut);

/// <summary>
/// Finds and runs external tools, such as d365fo. An interface, so tests can use a fake
/// instead of starting real processes.
/// </summary>
public interface IToolRunner
{
    /// <summary>Returns the full path of <paramref name="name"/> on PATH, or null.</summary>
    string? Find(string name);

    /// <summary>Runs <paramref name="path"/> with the arguments and waits for it to stop.</summary>
    ToolResult Run(string path, IReadOnlyList<string> arguments, TimeSpan timeout);
}

/// <summary>Runs real processes.</summary>
public sealed class ProcessToolRunner : IToolRunner
{
    public string? Find(string name)
    {
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // On Windows a command is a file with an extension from PATHEXT (d365fo.cmd, x.exe).
        // npm also puts an extension-less shell script next to the .cmd; Windows cannot run it.
        var names = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD")
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(ext => name + ext.ToLowerInvariant())
                .ToArray()
            : [name];

        foreach (var directory in directories)
        {
            foreach (var candidate in names)
            {
                var path = Path.Combine(directory, candidate);
                if (File.Exists(path))
                {
                    return path;
                }
            }
        }

        return null;
    }

    public ToolResult Run(string path, IReadOnlyList<string> arguments, TimeSpan timeout)
    {
        var startInfo = new ProcessStartInfo(path)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Could not start '{path}'.");

        // Read both streams at the same time, so a full buffer cannot block the process.
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit(timeout))
        {
            process.Kill(entireProcessTree: true);
            return new ToolResult(-1, "", "", TimedOut: true);
        }

        return new ToolResult(process.ExitCode, output.Result, error.Result, TimedOut: false);
    }
}
