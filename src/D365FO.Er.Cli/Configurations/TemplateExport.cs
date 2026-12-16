using System.Xml.Linq;

namespace D365FO.Er.Cli.Configurations;

/// <summary>Writes the template files (.docx, .xlsx) that a format holds in its XML to disk.</summary>
public static class TemplateExport
{
    /// <summary>
    /// Writes each template of the newest format version in <paramref name="file"/> to
    /// <paramref name="folder"/> (default: the folder of the file). One template is named
    /// after the configuration; more than one also take their own file names.
    /// </summary>
    public static object Write(string file, string? folder, bool placeholders = false)
    {
        if (!File.Exists(file))
        {
            throw new ConfigurationReadException("FILE_NOT_FOUND", $"File '{file}' does not exist.");
        }

        XDocument doc;
        try
        {
            doc = XDocument.Load(file);
        }
        catch (System.Xml.XmlException ex)
        {
            throw new ConfigurationReadException("NOT_XML", $"File '{file}' is not XML: {ex.Message}");
        }

        var name = doc.Root?.Element("Solution")?.Element("ERSolution")?.Attribute("Name")?.Value
            ?? Path.GetFileNameWithoutExtension(file);
        var version = doc.Root?.Element("Contents.")?.Elements("ERFormatVersion")
            .OrderBy(v => int.TryParse(v.Attribute("Number")?.Value, out var n) ? n : 0).LastOrDefault()
            ?? throw new ConfigurationReadException("NOT_A_FORMAT", $"File '{file}' holds no format.");

        var templates = version.Descendants("ERTextFormatExcelTemplate")
            .Select(t => (FileName: t.Attribute("Filename")?.Value ?? "", Contents: t.Element("Contents.")?.Value.Trim() ?? ""))
            .Where(t => t.Contents.Length > 0 && !t.FileName.StartsWith('<'))
            .GroupBy(t => t.FileName, StringComparer.OrdinalIgnoreCase).Select(g => g.Last())
            .ToList();
        if (templates.Count == 0)
        {
            throw new ConfigurationReadException("NO_TEMPLATE", $"The format in '{file}' holds no template file.");
        }

        folder = Path.GetFullPath(folder ?? Path.GetDirectoryName(Path.GetFullPath(file))!);
        Directory.CreateDirectory(folder);
        var invalid = Path.GetInvalidFileNameChars();
        string Safe(string s) => new(s.Select(c => invalid.Contains(c) ? '_' : c).ToArray());

        var written = new List<object>();
        var paths = templates.Select(t => Path.Combine(folder, Safe(templates.Count == 1
            ? name + Path.GetExtension(t.FileName)
            : name + " - " + t.FileName))).ToList();
        if (paths.FirstOrDefault(File.Exists) is { } existing)
        {
            throw new ConfigurationReadException("FILE_EXISTS", $"'{existing}' already exists. Move it, or give another --out folder.");
        }

        for (var i = 0; i < templates.Count; i++)
        {
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(templates[i].Contents);
            }
            catch (FormatException)
            {
                throw new ConfigurationReadException("INVALID_TEMPLATE", $"Template '{templates[i].FileName}' is not base64.");
            }

            var filled = 0;
            if (placeholders && paths[i].EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
            {
                (bytes, filled) = Scaffolding.WordPlaceholders.Fill(bytes);
            }

            File.WriteAllBytes(paths[i], bytes);
            written.Add(new { file = paths[i], template = templates[i].FileName, bytes = bytes.Length, placeholdersFilled = filled });
        }

        return new
        {
            configuration = name,
            templates = written,
            next = "Edit the template in Word, keeping the content controls, then load it in the ER format designer (Attachments).",
        };
    }
}
