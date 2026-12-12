using System.Reflection;

namespace D365FO.Er.Cli;

/// <summary>
/// Turns command-line arguments into an <see cref="Envelope"/>.
/// Kept separate from Program.cs so tests can call it directly,
/// without starting a process or capturing console output.
/// </summary>
public static class CliApp
{
    public static Envelope Run(string[] args)
    {
        // For now we read the first argument by hand; a proper command-line
        // parser comes in when there are enough commands to need one.
        var command = args.Length > 0 ? args[0] : "help";

        return command switch
        {
            "version" or "--version" => Version(),
            "help" or "--help" or "-h" => Help(),
            _ => Envelope.Failure(command, "UNKNOWN_COMMAND",
                $"Unknown command '{command}'. Run 'd365fo-er help' to see the commands."),
        };
    }

    private static Envelope Version()
    {
        var version = typeof(CliApp).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion ?? "unknown";

        return Envelope.Success("version", new
        {
            name = "d365fo-er",
            version,
            runtime = Environment.Version.ToString(),
        });
    }

    private static Envelope Help() => Envelope.Success("help", new
    {
        usage = "d365fo-er <command>",
        commands = new[]
        {
            new { name = "version", description = "Show the CLI version." },
            new { name = "help", description = "Show this list of commands." },
        },
    });
}
