using System.Text;
using D365FO.Er.Cli;

// Entry point: run the command, print its JSON envelope, and set the exit code.
var result = CliApp.Run(args);

// Write UTF-8 bytes. Console.WriteLine uses the console code page on Windows, which
// garbles names and label texts in other languages (Arabic, Czech, Japanese, ...).
using (var stdout = Console.OpenStandardOutput())
{
    var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(result.ToJson() + Environment.NewLine);
    stdout.Write(bytes);
}

// Exit code 0 means success, 1 means failure, so scripts and agents can check it.
return result.Ok ? 0 : 1;
