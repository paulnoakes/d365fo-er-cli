using System.Text.Json;

namespace D365FO.Er.Cli;

/// <summary>A workspace file that cannot be used.</summary>
public sealed class WorkspaceException(string message) : Exception(message);

/// <summary>
/// Where 'scaffold' writes when there is no --out, and why.
/// </summary>
/// <param name="Folder">The full path of the folder; null means the current folder.</param>
/// <param name="Source">"environment" (D365FO_ER_OUT), "workspace" (a workspace file) or "default".</param>
/// <param name="WorkspaceFile">The workspace file that was found, also when it sets no output folder.</param>
public sealed record OutputFolderSetting(string? Folder, string Source, string? WorkspaceFile = null);

/// <summary>
/// The workspace file, <c>.d365fo-er.json</c>: settings for one workspace (for example one
/// customer's repository). The CLI looks for it in the current folder, then in each parent
/// folder, and uses the first one it finds. A relative path in it is relative to the
/// folder of the file.
/// </summary>
public static class Workspace
{
    public const string FileName = ".d365fo-er.json";

    /// <summary>The environment variable that sets the output folder for one shell. It wins over the workspace file.</summary>
    public const string OutputFolderVariable = "D365FO_ER_OUT";

    private static readonly string[] Keys = ["output"];

    /// <summary>The first workspace file in <paramref name="startFolder"/> or a parent folder, or null.</summary>
    public static string? FindFile(string startFolder)
    {
        for (var folder = new DirectoryInfo(Path.GetFullPath(startFolder)); folder is not null; folder = folder.Parent)
        {
            var file = Path.Combine(folder.FullName, FileName);
            if (File.Exists(file))
            {
                return file;
            }
        }

        return null;
    }

    /// <summary>The output folder of a workspace file, as a full path; null when the file sets none.</summary>
    /// <exception cref="WorkspaceException">The file is not valid JSON, has an unknown key or a wrong value.</exception>
    public static string? LoadOutput(string file)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllText(file),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            throw new WorkspaceException($"The workspace file '{file}' is not valid JSON: {ex.Message}");
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new WorkspaceException($"The workspace file '{file}' must hold a JSON object, for example {{ \"output\": \"er\" }}.");
            }

            string? output = null;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!Keys.Contains(property.Name))
                {
                    throw new WorkspaceException(
                        $"The workspace file '{file}' has an unknown key '{property.Name}'. Valid keys: {string.Join(", ", Keys)}.");
                }

                if (property.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(property.Value.GetString()))
                {
                    throw new WorkspaceException($"In the workspace file '{file}', 'output' must be a folder path (text).");
                }

                output = property.Value.GetString()!.Trim();
            }

            return output is null ? null : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, output));
        }
    }

    /// <summary>
    /// The output folder: <paramref name="environmentValue"/> (D365FO_ER_OUT) if set, else the
    /// workspace file found from <paramref name="startFolder"/>, else the current folder.
    /// </summary>
    /// <exception cref="WorkspaceException">The workspace file that applies cannot be used.</exception>
    public static OutputFolderSetting ResolveOutput(string? environmentValue, string startFolder)
    {
        var file = FindFile(startFolder);
        if (!string.IsNullOrWhiteSpace(environmentValue))
        {
            return new OutputFolderSetting(Path.GetFullPath(environmentValue.Trim()), "environment", file);
        }

        if (file is not null && LoadOutput(file) is { } folder)
        {
            return new OutputFolderSetting(folder, "workspace", file);
        }

        return new OutputFolderSetting(null, "default", file);
    }
}
