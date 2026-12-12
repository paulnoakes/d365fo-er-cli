using D365FO.Er.Cli;

// Entry point: run the command, print its JSON envelope, and set the exit code.
var result = CliApp.Run(args);

Console.WriteLine(result.ToJson());

// Exit code 0 means success, 1 means failure, so scripts and agents can check it.
return result.Ok ? 0 : 1;
