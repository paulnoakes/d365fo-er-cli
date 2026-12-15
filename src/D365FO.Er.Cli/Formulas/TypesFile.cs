using System.Text.Json;
using D365FO.Er.Cli.Scaffolding;

namespace D365FO.Er.Cli.Formulas;

/// <summary>
/// A JSON file of path types for 'formula compile --types':
/// <code>{ "Tables/CustTable": "list", "Tables/CustTable/AccountNum": "string" }</code>
/// Paths are written as ER writes ItemPath: names joined by '/'. Type names are those of a
/// model spec (string, real, integer, int64, boolean, date, datetime, enum, record, list, ...).
/// </summary>
public static class TypesFile
{
    public static Dictionary<string, ErType> Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new FormulaException("FILE_NOT_FOUND", $"File '{path}' does not exist.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            throw new FormulaException("INVALID_TYPES", $"File '{path}' is not valid JSON: {ex.Message}");
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new FormulaException("INVALID_TYPES", $"File '{path}' must hold a JSON object of path → type name.");
            }

            var types = new Dictionary<string, ErType>(StringComparer.Ordinal);
            foreach (var p in document.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.String || !ModelSpec.Types.TryGetValue(p.Value.GetString()!, out var code))
                {
                    throw new FormulaException("INVALID_TYPES",
                        $"In '{path}', the type of '{p.Name}' must be one of: {string.Join(", ", ModelSpec.Types.Keys)}.");
                }

                types[p.Name] = (ErType)code;
            }

            return types;
        }
    }
}
