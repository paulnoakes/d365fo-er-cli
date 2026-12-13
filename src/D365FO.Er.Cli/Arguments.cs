namespace D365FO.Er.Cli;

/// <summary>
/// The arguments after the command name: positional values and "--name value" options.
/// Small on purpose; a full parser comes in when the commands need one.
/// </summary>
public sealed class Arguments
{
    private readonly Dictionary<string, string> _options;

    private Arguments(List<string> positional, Dictionary<string, string> options, List<string> problems)
    {
        Positional = positional;
        _options = options;
        Problems = problems;
    }

    public IReadOnlyList<string> Positional { get; }

    /// <summary>Options without a value, for example "--kind" at the end.</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <param name="args">The arguments after the command (and subcommand) name.</param>
    public static Arguments Parse(IEnumerable<string> args)
    {
        var positional = new List<string>();
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();

        using var e = args.GetEnumerator();
        while (e.MoveNext())
        {
            var arg = e.Current;
            if (arg.StartsWith("--", StringComparison.Ordinal) && arg.Length > 2)
            {
                var name = arg[2..];
                if (e.MoveNext())
                {
                    options[name] = e.Current;
                }
                else
                {
                    problems.Add($"Option '--{name}' needs a value.");
                }
            }
            else
            {
                positional.Add(arg);
            }
        }

        return new Arguments(positional, options, problems);
    }

    public string? Option(string name) => _options.GetValueOrDefault(name);

    public IEnumerable<string> OptionNames => _options.Keys;

    /// <summary>The value of an integer option, the default if absent, or null if it is not a number.</summary>
    public int? IntOption(string name, int defaultValue) =>
        _options.TryGetValue(name, out var value) ? (int.TryParse(value, out var n) && n > 0 ? n : null) : defaultValue;
}
