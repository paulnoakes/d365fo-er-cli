using System.Reflection;
using D365FO.Er.Cli;

// Entry point. For now we read the first argument by hand; a proper
// command-line parser comes in when there are enough commands to need one.
var command = args.Length > 0 ? args[0] : "help";

Envelope result = command switch
{
    "version" or "--version" => Version(),
    "help" or "--help" or "-h" => Help(),
    _ => Envelope.Failure(command, "UNKNOWN_COMMAND",
        $"Unknown command '{command}'. Run 'd365fo-er help' to see the commands."),
};

Console.WriteLine(result.ToJson());

// Exit code 0 means success, 1 means failure, so scripts and agents can check it.
return result.Ok ? 0 : 1;

static Envelope Version()
{
    var version = Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
        .InformationalVersion ?? "unknown";

    return Envelope.Success("version", new
    {
        name = "d365fo-er",
        version,
        runtime = Environment.Version.ToString(),
    });
}

static Envelope Help() => Envelope.Success("help", new
{
    usage = "d365fo-er <command>",
    commands = new[]
    {
        new { name = "version", description = "Show the CLI version." },
        new { name = "help", description = "Show this list of commands." },
    },
});
