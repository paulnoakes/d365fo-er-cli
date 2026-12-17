using System.Globalization;
using System.Reflection;
using D365FO.Er.Cli.Configurations;
using D365FO.Er.Cli.Index;
using D365FO.Er.Cli.Scaffolding;
using D365FO.Er.Cli.Tools;
using D365FO.Er.Cli.Validation;

namespace D365FO.Er.Cli;

/// <summary>What the commands use from outside. Tests replace these; null means the real thing.</summary>
/// <param name="Tools">Runs external tools (d365fo).</param>
/// <param name="IndexPath">The configuration index file.</param>
/// <param name="OutputFolderPath">The folder that 'scaffold' writes to when there is no --out.</param>
/// <param name="WorkingFolder">The folder where the workspace file search starts (the current folder).</param>
public sealed record CliContext(IToolRunner? Tools = null, string? IndexPath = null, string? OutputFolderPath = null, string? WorkingFolder = null)
{
    public IToolRunner ToolRunner => Tools ?? new ProcessToolRunner();

    public string Index => IndexPath ?? ConfigurationIndex.DefaultPath();

    /// <summary>Where 'scaffold' writes when there is no --out (see <see cref="Workspace.ResolveOutput"/>).</summary>
    /// <exception cref="WorkspaceException">The workspace file cannot be used.</exception>
    public OutputFolderSetting Output() => OutputFolderPath is not null
        ? new OutputFolderSetting(Path.GetFullPath(OutputFolderPath), "context")
        : Workspace.ResolveOutput(Environment.GetEnvironmentVariable(Workspace.OutputFolderVariable),
            WorkingFolder ?? Directory.GetCurrentDirectory());
}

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
        ("decompile", "d365fo-er decompile <file> [--component <kind|name>] [--path <path>] [--depth <n>] [--max-nodes <n>] [--language <id>]",
            "Show one exported ER configuration as a readable tree: model records and fields, data sources, format elements with their bindings, mapping bindings, and the delta of a derived component."),
        ("template", "d365fo-er template <file> [--out <folder>] [--placeholders on|off] [--set <template file>]",
            "Write the template files (.docx, .xlsx) of a format configuration to disk, to edit in Word or Excel; with --placeholders on, bound Word content controls get sample values. --set puts an edited template back in the format file."),
        ("validate", "d365fo-er validate <file> [--aot on|off] [--max-issues <n>]",
            "Check one exported ER configuration: references to other configurations and their versions (in the index), bindings against the data model and the format, the data source names in formulas, and AOT names in data sources (through d365fo)."),
        ("scaffold", "d365fo-er scaffold model|mapping|format|derive|flatten --name <name> --provider <provider> [--spec <json>] [--model <file|id|name>] [--from <file|id|name>] [--root <record>] [--type xml|text|json|word] [--footer <field>] [--document-type <type>] [--placeholders on|off] [--embedded-fonts remove|keep] [--aot on|off] [--status completed|draft] [--out <file|folder>]",
            "Write a new configuration file to import into ER: a data model (from a JSON spec), a model mapping or a format for a data model (an XML format gets one element per model field, bound to it), or a configuration derived from another one, or (flatten) new configurations for a model, a model mapping and its formats, with only what the formats use."),
        ("modify", "d365fo-er modify <file> --spec <changes.json> [--language <id>] [--description <text>] [--version <n>] [--dry-run on|off] [--out <file|folder>]",
            "Change an existing data model configuration from a JSON spec of changes (add or remove records, fields, enums and values, set labels), check it as validate does, and write it as the next version. The input file is not changed."),
        ("formula", "d365fo-er formula compile <text> [--model <file|id|name>] [--root <record>] [--types <file.json>] [--target <type>] | check <file> [--max-issues <n>]",
            "Compile a formula into the expression tree that ER stores next to its text (compile), or find the formulas in a configuration whose text and stored tree do not agree (check)."),
        ("index", "d365fo-er index add <folder> | refresh | status | remove <folder>",
            "Keep the configuration index: a catalogue of the ER exports in the folders you add."),
        ("search", "d365fo-er search [text] [--kind <kind>] [--country <code>] [--parent <id|name>] [--limit <n>]",
            "Find configurations in the index by name, description, ID, kind, country or parent."),
        ("show", "d365fo-er show <id|name> [--version <n>]",
            "Show one configuration from the index: its versions, parent chain, children, and components with their data model and base resolved."),
        ("find", "d365fo-er find <field|element|datasource|formula|function> [text] [--kind <kind>] [--in <id|name>] [--limit <n>]",
            "Search inside the newest version of each indexed configuration: model fields, format elements, data sources, formulas, and formula functions with examples."),
        ("doctor", "d365fo-er doctor",
            "Check the setup: this CLI, d365fo-cli (installed, its version, and 'd365fo doctor'), and the configuration index."),
        ("version", "d365fo-er version", "Show the CLI version."),
        ("help", "d365fo-er help", "Show this list of commands."),
    ];

    /// <summary>Runs a command with a fake tool runner (used by tests).</summary>
    public static Envelope Run(string[] args, IToolRunner tools) => Run(args, new CliContext(Tools: tools));

    public static Envelope Run(string[] args, CliContext? context = null)
    {
        context ??= new CliContext();
        var command = args.Length > 0 ? args[0] : "help";
        var rest = Arguments.Parse(args.Skip(1));

        if (rest.Problems.Count > 0)
        {
            return Envelope.Failure(command, "INVALID_ARGUMENT", string.Join(" ", rest.Problems));
        }

        return command switch
        {
            "info" => Info(rest),
            "template" => Template(rest),
            "decompile" => Decompile(rest, context),
            "validate" => Validate(rest, context),
            "scaffold" => Scaffold(rest, context),
            "modify" => Modify(rest, context),
            "formula" => Formula(rest, context),
            "index" => IndexCommand(rest, context),
            "search" => Search(rest, context),
            "show" => Show(rest, context),
            "find" => Find(rest, context),
            "doctor" => Doctor.Run(CliVersion(), context.ToolRunner, context.Index, context.Output),
            "version" or "--version" => Version(),
            "help" or "--help" or "-h" => Help(),
            _ => Envelope.Failure(command, "UNKNOWN_COMMAND",
                $"Unknown command '{command}'. Run 'd365fo-er help' to see the commands."),
        };
    }

    private static Envelope Info(Arguments args)
    {
        if (args.Positional.Count < 1 || string.IsNullOrWhiteSpace(args.Positional[0]))
        {
            return Envelope.Failure("info", "MISSING_ARGUMENT",
                "Give the path of an exported ER configuration file: d365fo-er info <file>");
        }

        try
        {
            return Envelope.Success("info", ConfigurationReader.Read(args.Positional[0]));
        }
        catch (ConfigurationReadException ex)
        {
            return Envelope.Failure("info", ex.Code, ex.Message);
        }
    }

    private static Envelope Template(Arguments args)
    {
        if (args.Positional.Count < 1 || string.IsNullOrWhiteSpace(args.Positional[0]))
        {
            return Envelope.Failure("template", "MISSING_ARGUMENT",
                "Give the path of an exported ER format configuration: d365fo-er template <file> [--out <folder>]");
        }

        try
        {
            var placeholders = (args.Option("placeholders") ?? "off").ToLowerInvariant();
            if (placeholders is not ("on" or "off"))
            {
                return Envelope.Failure("template", "INVALID_ARGUMENT", "Use --placeholders on|off.");
            }

            if (args.Option("set") is { } set)
            {
                return Envelope.Success("template", TemplateExport.Set(args.Positional[0], set));
            }

            return Envelope.Success("template", TemplateExport.Write(args.Positional[0], args.Option("out"), placeholders == "on"));
        }
        catch (ConfigurationReadException ex)
        {
            return Envelope.Failure("template", ex.Code, ex.Message);
        }
    }

    private static Envelope Decompile(Arguments args, CliContext context)
    {
        if (args.Positional.Count < 1 || string.IsNullOrWhiteSpace(args.Positional[0]))
        {
            return Envelope.Failure("decompile", "MISSING_ARGUMENT",
                "Give the path of an exported ER configuration file: d365fo-er decompile <file>");
        }

        var maxNodes = args.IntOption("max-nodes", 2000);
        var depth = args.IntOption("depth", int.MaxValue);
        if (maxNodes is null || depth is null)
        {
            return Envelope.Failure("decompile", "INVALID_ARGUMENT", "--depth and --max-nodes must be whole numbers greater than 0.");
        }

        // The index, if there is one, gives the files of parent configurations (for their labels).
        using var index = ConfigurationIndex.Open(context.Index, create: false);
        var options = new DecompileOptions(
            Language: args.Option("language") ?? "en-us",
            Component: args.Option("component"),
            Path: args.Option("path"),
            Depth: depth == int.MaxValue ? null : depth,
            MaxNodes: maxNodes.Value,
            ParentFile: index is null ? null : index.FileOf);

        try
        {
            return Envelope.Success("decompile", Decompiler.Decompile(args.Positional[0], options));
        }
        catch (ConfigurationReadException ex)
        {
            return Envelope.Failure("decompile", ex.Code, ex.Message);
        }
    }

    private static Envelope Validate(Arguments args, CliContext context)
    {
        if (args.Positional.Count < 1 || string.IsNullOrWhiteSpace(args.Positional[0]))
        {
            return Envelope.Failure("validate", "MISSING_ARGUMENT",
                "Give the path of an exported ER configuration file: d365fo-er validate <file>");
        }

        var maxIssues = args.IntOption("max-issues", 500);
        if (maxIssues is null)
        {
            return Envelope.Failure("validate", "INVALID_ARGUMENT", "--max-issues must be a whole number greater than 0.");
        }

        var aot = args.Option("aot") ?? "on";
        if (aot is not ("on" or "off"))
        {
            return Envelope.Failure("validate", "INVALID_ARGUMENT", "--aot must be 'on' or 'off'.");
        }

        // The index, if there is one, gives the files of referenced configurations.
        using var index = ConfigurationIndex.Open(context.Index, create: false);
        var options = new ValidateOptions(index, aot == "on" ? AotLookup.Create(context.ToolRunner) : null, maxIssues.Value);
        try
        {
            return Envelope.Success("validate", Validator.Validate(args.Positional[0], options));
        }
        catch (ConfigurationReadException ex)
        {
            return Envelope.Failure("validate", ex.Code, ex.Message);
        }
    }

    private static Envelope Scaffold(Arguments args, CliContext context)
    {
        var sub = args.Positional.Count > 0 ? args.Positional[0] : "";
        var command = $"scaffold {sub}".Trim();
        if (sub is not ("model" or "mapping" or "format" or "derive" or "flatten"))
        {
            return Envelope.Failure(command, "MISSING_ARGUMENT",
                "Say what to scaffold: d365fo-er scaffold model|mapping|format|derive|flatten --name <name> --provider <provider> ...");
        }

        // flatten takes the names of its configurations from its spec.
        var name = sub == "flatten" ? args.Option("name") ?? "-" : args.Option("name");
        var provider = args.Option("provider");
        if (sub == "flatten" && args.Option("spec") is null)
        {
            return Envelope.Failure(command, "MISSING_ARGUMENT", "Give --spec: the JSON file that names the model, the mapping and the formats to flatten.");
        }

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(provider))
        {
            return Envelope.Failure(command, "MISSING_ARGUMENT",
                "Give --name (the new configuration) and --provider (your active ER configuration provider, so that you can edit it).");
        }

        var status = (args.Option("status") ?? "completed").ToLowerInvariant();
        if (status is not ("completed" or "draft"))
        {
            return Envelope.Failure(command, "INVALID_ARGUMENT", "--status must be 'completed' or 'draft'.");
        }

        // Print management lists an ER format for a document type only when its
        // configuration has a business document type tag with the PrintMgmtDocumentType value.
        var documentType = args.Option("document-type")?.Trim();
        if (documentType is not null)
        {
            if (sub != "format")
            {
                return Envelope.Failure(command, "INVALID_ARGUMENT", "--document-type is only for scaffold format.");
            }

            if (!(args.Option("aot") ?? "on").Equals("off", StringComparison.OrdinalIgnoreCase)
                && D365foAotTypes.Create(context.ToolRunner)?.EnumValues("PrintMgmtDocumentType") is { Count: > 0 } values)
            {
                var match = values.FirstOrDefault(v => v.Equals(documentType, StringComparison.OrdinalIgnoreCase));
                if (match is null)
                {
                    return Envelope.Failure(command, "INVALID_ARGUMENT",
                        $"'{documentType}' is not a value of PrintMgmtDocumentType. Values: {string.Join(", ", values)}.");
                }

                documentType = match;
            }
        }

        // Without --out, write to the output folder (D365FO_ER_OUT or the workspace file).
        // The end separator marks it as a folder, so that it is created when it does not exist.
        var output = args.Option("out");
        if (output is null)
        {
            try
            {
                if (context.Output().Folder is { } folder)
                {
                    output = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
                }
            }
            catch (WorkspaceException ex)
            {
                return Envelope.Failure(command, "INVALID_WORKSPACE", ex.Message);
            }
        }

        var placeholders = (args.Option("placeholders") ?? "on").ToLowerInvariant();
        var fonts = (args.Option("embedded-fonts") ?? "remove").ToLowerInvariant();
        if (placeholders is not ("on" or "off") || fonts is not ("remove" or "keep"))
        {
            return Envelope.Failure(command, "INVALID_ARGUMENT", "Use --placeholders on|off and --embedded-fonts remove|keep.");
        }

        var options = new ScaffoldOptions(name.Trim(), provider.Trim(), args.Option("provider-url"), args.Option("description"),
            args.Option("country"), status, output, args.Option("language") ?? "en-us", documentType,
            placeholders == "on", fonts == "keep");

        try
        {
            object result = sub switch
            {
                "model" => Scaffolder.Model(options, args.Option("spec") is { } spec
                    ? ModelSpec.Load(spec)
                    : ModelSpec.Empty(ModelSpec.CheckName(args.Option("root") ?? "Root", "--root"))),
                "mapping" => Scaffolder.Mapping(options, Source(args, "model", context), args.Option("root"),
                    args.Option("spec") is { } mappingSpec ? MappingSpec.Load(mappingSpec) : null,
                    args.Option("spec") is null || (args.Option("aot") ?? "on").Equals("off", StringComparison.OrdinalIgnoreCase)
                        ? null
                        : D365foAotTypes.Create(context.ToolRunner)),
                "format" => Scaffolder.Format(options, Source(args, "model", context), args.Option("root"),
                    (args.Option("type") ?? "xml").ToLowerInvariant(), args.Option("file-name"), args.Option("footer")),
                "flatten" => Flatten(options, args.Option("spec")!, context),
                _ => Scaffolder.Derive(options, Source(args, "from", context)),
            };
            return Envelope.Success(command, result);
        }
        catch (ScaffoldException ex)
        {
            return new Envelope(false, command, ex.Details, new EnvelopeError(ex.Code, ex.Message));
        }
        catch (IndexQueryException ex)
        {
            return new Envelope(false, command, ex.Details, new EnvelopeError(ex.Code, ex.Message));
        }
    }

    private static Envelope Modify(Arguments args, CliContext context)
    {
        const string command = "modify";
        if (args.Positional.Count < 1 || string.IsNullOrWhiteSpace(args.Positional[0]) || args.Option("spec") is null)
        {
            return Envelope.Failure(command, "MISSING_ARGUMENT",
                "Give the configuration file and the spec of changes: d365fo-er modify <file> --spec <changes.json>");
        }

        var dryRun = (args.Option("dry-run") ?? "off").ToLowerInvariant();
        if (dryRun is not ("on" or "off"))
        {
            return Envelope.Failure(command, "INVALID_ARGUMENT", "Use --dry-run on|off.");
        }

        int? version = null;
        if (args.Option("version") is { } versionText)
        {
            if (!int.TryParse(versionText, NumberStyles.None, CultureInfo.InvariantCulture, out var v) || v < 1)
            {
                return Envelope.Failure(command, "INVALID_ARGUMENT", "Use --version <n>, a whole number higher than the version of the file.");
            }

            version = v;
        }

        // Without --out, write to the output folder (D365FO_ER_OUT or the workspace file),
        // else next to the input file.
        var output = args.Option("out");
        if (output is null)
        {
            try
            {
                if (context.Output().Folder is { } folder)
                {
                    output = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
                }
            }
            catch (WorkspaceException ex)
            {
                return Envelope.Failure(command, "INVALID_WORKSPACE", ex.Message);
            }
        }

        try
        {
            var spec = ModelChangeSpec.Load(args.Option("spec")!);
            using var index = ConfigurationIndex.Open(context.Index, create: false);
            var options = new ModifyOptions(output, args.Option("language") ?? "en-us", args.Option("description"), dryRun == "on", version);
            return Envelope.Success(command, Scaffolder.ModifyModel(args.Positional[0], spec, options, index));
        }
        catch (ScaffoldException ex)
        {
            return new Envelope(false, command, ex.Details, new EnvelopeError(ex.Code, ex.Message));
        }
    }

    private static object Flatten(ScaffoldOptions options, string spec, CliContext context)
    {
        // The index gives the files of parent configurations, for the labels they hold.
        using var index = ConfigurationIndex.Open(context.Index, create: false);
        return Scaffolder.Flatten(options, FlattenSpec.Load(spec), index is null ? null : index.FileOf);
    }

    private static Envelope Formula(Arguments args, CliContext context)
    {
        const string command = "formula";
        var sub = args.Positional.Count > 0 ? args.Positional[0].ToLowerInvariant() : "";
        if (sub is not ("compile" or "check") || args.Positional.Count < 2 || string.IsNullOrWhiteSpace(args.Positional[1]))
        {
            return Envelope.Failure(command, "MISSING_ARGUMENT",
                "Use 'd365fo-er formula compile <text>' or 'd365fo-er formula check <file>'.");
        }

        if (sub == "check")
        {
            var maxIssues = args.IntOption("max-issues", 100);
            if (maxIssues is null)
            {
                return Envelope.Failure(command, "INVALID_ARGUMENT", "--max-issues must be a whole number greater than 0.");
            }

            var file = args.Positional[1];
            if (!File.Exists(file))
            {
                return Envelope.Failure(command, "FILE_NOT_FOUND", $"File '{file}' does not exist.");
            }

            try
            {
                var r = Formulas.FormulaChecker.Check(file, maxIssues.Value);
                return Envelope.Success(command, new
                {
                    file = Path.GetFullPath(file),
                    formulas = r.Formulas,
                    same = r.Same,
                    different = r.IssueCount,
                    skipped = r.Skipped,
                    truncated = r.IssueCount > r.Issues.Count,
                    issues = r.Issues.Select(i => new { holder = i.Holder, text = i.Text, code = i.Code, detail = i.Detail }),
                });
            }
            catch (System.Xml.XmlException ex)
            {
                return Envelope.Failure(command, "INVALID_XML", $"File '{file}' is not valid XML: {ex.Message}");
            }
        }

        try
        {
            var types = new Dictionary<string, Formulas.ErType>(StringComparer.Ordinal);
            if (args.Option("model") is { } model)
            {
                foreach (var (path, type) in Scaffolder.ModelTypes(Source(args, "model", context), args.Option("root")))
                {
                    types[path] = type;
                }
            }

            if (args.Option("types") is { } typesFile)
            {
                foreach (var (path, type) in Formulas.TypesFile.Load(typesFile))
                {
                    types[path] = type;
                }
            }

            Formulas.SlotType? target = null;
            if (args.Option("target") is { } targetName)
            {
                target = Enum.TryParse<Formulas.SlotType>(targetName, ignoreCase: true, out var t) && t is not (Formulas.SlotType.IntegerOrNumber or Formulas.SlotType.Int64OrNumber)
                    ? t
                    : throw new Formulas.FormulaException("INVALID_ARGUMENT",
                        "--target must be one of: boolean, string, real, integer, int64, date, datetime, enum, guid, record, list, container.");
            }

            var compiled = new Formulas.FormulaCompiler(new Formulas.DictionaryTypeResolver(types)).Compile(args.Positional[1], target);
            return Envelope.Success(command, new
            {
                text = compiled.Text,
                type = compiled.Type.ToString(),
                expression = compiled.Expression().ToString(),
            });
        }
        catch (Formulas.FormulaException ex)
        {
            return Envelope.Failure(command, ex.Code, ex.Position >= 0 ? $"{ex.Message} (position {ex.Position})" : ex.Message);
        }
        catch (ScaffoldException ex)
        {
            return Envelope.Failure(command, ex.Code, ex.Message);
        }
        catch (IndexQueryException ex)
        {
            return new Envelope(false, command, ex.Details, new EnvelopeError(ex.Code, ex.Message));
        }
    }

    /// <summary>The file named by --model or --from: a path, or a configuration GUID or name in the index.</summary>
    private static string Source(Arguments args, string option, CliContext context)
    {
        var value = args.Option(option);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ScaffoldException("MISSING_ARGUMENT", $"Give --{option}: a configuration file, or a configuration GUID or name in the index.");
        }

        if (File.Exists(value))
        {
            return value;
        }

        using var index = ConfigurationIndex.Open(context.Index, create: false);
        return index is null
            ? throw new ScaffoldException("FILE_NOT_FOUND",
                $"'{value}' is not a file, and there is no configuration index to look it up in.")
            : index.ResolveFile(value);
    }

    private static Envelope IndexCommand(Arguments args, CliContext context)
    {
        var sub = args.Positional.Count > 0 ? args.Positional[0] : "";
        var name = $"index {sub}".Trim();
        var folder = args.Positional.Count > 1 ? args.Positional[1] : null;

        switch (sub)
        {
            case "add":
                if (string.IsNullOrWhiteSpace(folder))
                {
                    return Envelope.Failure(name, "MISSING_ARGUMENT", "Give a folder: d365fo-er index add <folder>");
                }

                if (!Directory.Exists(folder))
                {
                    return Envelope.Failure(name, "FOLDER_NOT_FOUND", $"Folder '{folder}' does not exist.");
                }

                using (var index = ConfigurationIndex.Open(context.Index, create: true)!)
                {
                    return Envelope.Success(name, index.AddFolder(folder));
                }

            case "refresh":
                using (var index = ConfigurationIndex.Open(context.Index, create: false))
                {
                    return index is null
                        ? NoIndex(name, context)
                        : Envelope.Success(name, index.Refresh());
                }

            case "status":
                using (var index = ConfigurationIndex.Open(context.Index, create: false))
                {
                    return Envelope.Success(name, index?.Status() ?? new { indexPath = context.Index, exists = false });
                }

            case "remove":
                if (string.IsNullOrWhiteSpace(folder))
                {
                    return Envelope.Failure(name, "MISSING_ARGUMENT", "Give a folder: d365fo-er index remove <folder>");
                }

                using (var index = ConfigurationIndex.Open(context.Index, create: false))
                {
                    if (index is null)
                    {
                        return NoIndex(name, context);
                    }

                    return index.RemoveFolder(folder)
                        ? Envelope.Success(name, new { removed = ConfigurationIndex.NormalizeFolder(folder) })
                        : Envelope.Failure(name, "FOLDER_NOT_IN_INDEX",
                            $"Folder '{ConfigurationIndex.NormalizeFolder(folder)}' is not in the index. Run 'd365fo-er index status' to see the folders.");
                }

            default:
                return Envelope.Failure(name, sub == "" ? "MISSING_ARGUMENT" : "UNKNOWN_COMMAND",
                    "Use: d365fo-er index add <folder> | refresh | status | remove <folder>");
        }
    }

    private static Envelope Search(Arguments args, CliContext context)
    {
        var limit = args.IntOption("limit", 50);
        if (limit is null)
        {
            return Envelope.Failure("search", "INVALID_ARGUMENT", "--limit must be a whole number greater than 0.");
        }

        return WithIndex("search", context, index => index.Search(
            args.Positional.Count > 0 ? string.Join(' ', args.Positional) : null,
            args.Option("kind"), args.Option("country"), args.Option("parent"), limit.Value));
    }

    private static Envelope Show(Arguments args, CliContext context)
    {
        if (args.Positional.Count == 0)
        {
            return Envelope.Failure("show", "MISSING_ARGUMENT", "Give a configuration ID or name: d365fo-er show <id|name>");
        }

        var version = args.Option("version");
        if (version is not null && !int.TryParse(version, out _))
        {
            return Envelope.Failure("show", "INVALID_ARGUMENT", "--version must be a whole number.");
        }

        return WithIndex("show", context, index => index.Show(
            string.Join(' ', args.Positional), version is null ? null : int.Parse(version)));
    }

    private static Envelope Find(Arguments args, CliContext context)
    {
        var what = args.Positional.Count > 0 ? args.Positional[0].ToLowerInvariant() : null;
        if (what is null || !ConfigurationIndex.FindTargets.Contains(what))
        {
            return Envelope.Failure("find", what is null ? "MISSING_ARGUMENT" : "INVALID_ARGUMENT",
                $"Say what to find: d365fo-er find <{string.Join('|', ConfigurationIndex.FindTargets)}> [text]");
        }

        var text = args.Positional.Count > 1 ? string.Join(' ', args.Positional.Skip(1)) : null;
        if (text is null && what is not "function" && args.Option("in") is null)
        {
            return Envelope.Failure("find", "MISSING_ARGUMENT",
                $"Give the text to find, or --in <configuration>: d365fo-er find {what} <text>");
        }

        var limit = args.IntOption("limit", 50);
        if (limit is null)
        {
            return Envelope.Failure("find", "INVALID_ARGUMENT", "--limit must be a whole number greater than 0.");
        }

        return WithIndex("find", context, index =>
            index.Find(what, text, args.Option("kind"), args.Option("in"), limit.Value));
    }

    private static Envelope WithIndex(string command, CliContext context, Func<ConfigurationIndex, object> query)
    {
        using var index = ConfigurationIndex.Open(context.Index, create: false);
        if (index is null)
        {
            return NoIndex(command, context);
        }

        try
        {
            return Envelope.Success(command, query(index));
        }
        catch (IndexQueryException ex)
        {
            return new Envelope(false, command, ex.Details, new EnvelopeError(ex.Code, ex.Message));
        }
    }

    private static Envelope NoIndex(string command, CliContext context) =>
        Envelope.Failure(command, "INDEX_NOT_FOUND",
            $"There is no configuration index at '{context.Index}'. Run 'd365fo-er index add <folder>' first.");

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
