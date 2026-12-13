using System.Reflection;
using D365FO.Er.Cli.Configurations;
using D365FO.Er.Cli.Tools;

namespace D365FO.Er.Cli;

/// <summary>
/// Turns command-line arguments into an <see cref="Envelope"/>.
/// Kept separate from Program.cs so tests can call it directly,
/// without starting a process or capturing console output.
/// </summary>
public static class CliApp
{
    /// <summary>The commands, as 'help' lists them. The skill's command table must match.</summary>
    private static readonly (string Name, string Usage, string Description)[] Commands =
    [
        ("info", "d365fo-er info <file>",
            "Read one exported ER configuration and report its name, kind, version, parent and components."),
        ("doctor", "d365fo-er doctor",
            "Check the setup: this CLI, and d365fo-cli (installed, its version, and 'd365fo doctor')."),
        ("version", "d365fo-er version", "Show the CLI version."),
        ("help", "d365fo-er help", "Show this list of commands."),
    ];

    /// <param name="tools">Runs external tools (d365fo). Tests pass a fake; null runs real processes.</param>
    public static Envelope Run(string[] args, IToolRunner? tools = null)
    {
        // For now we read the first argument by hand; a proper command-line
        // parser comes in when there are enough commands to need one.
        var command = args.Length > 0 ? args[0] : "help";

        return command switch
        {
            "info" => Info(args),
            "doctor" => Doctor.Run(CliVersion(), tools ?? new ProcessToolRunner()),
            "version" or "--version" => Version(),
            "help" or "--help" or "-h" => Help(),
            _ => Envelope.Failure(command, "UNKNOWN_COMMAND",
                $"Unknown command '{command}'. Run 'd365fo-er help' to see the commands."),
        };
    }

    private static Envelope Info(string[] args)
    {
        if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
        {
            return Envelope.Failure("info", "MISSING_ARGUMENT",
                "Give the path of an exported ER configuration file: d365fo-er info <file>");
        }

        try
        {
            return Envelope.Success("info", ConfigurationReader.Read(args[1]));
        }
        catch (ConfigurationReadException ex)
        {
            return Envelope.Failure("info", ex.Code, ex.Message);
        }
    }

    private static string CliVersion() => typeof(CliApp).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
        .InformationalVersion ?? "unknown";

    private static Envelope Version() => Envelope.Success("version", new
    {
        name = "d365fo-er",
        version = CliVersion(),
        runtime = Environment.Version.ToString(),
    });

    private static Envelope Help() => Envelope.Success("help", new
    {
        usage = "d365fo-er <command> [arguments]",
        commands = Commands.Select(c => new { name = c.Name, usage = c.Usage, description = c.Description }),
    });
}
