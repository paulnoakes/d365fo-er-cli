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
    /// <summary>
    /// Puts <paramref name="templateFile"/> in place of the template of the format in
    /// <paramref name="file"/> (each version that holds a template of that name), and saves
    /// the file. The format has to hold exactly one template file.
    /// </summary>
    public static object Set(string file, string templateFile)
    {
        if (!File.Exists(templateFile))
        {
            throw new ConfigurationReadException("FILE_NOT_FOUND", $"File '{templateFile}' does not exist.");
        }

        var doc = Load(file);
        var contents = doc.Root?.Element("Contents.")?.Elements("ERFormatVersion")
            .SelectMany(v => v.Descendants("ERTextFormatExcelTemplate"))
            .Where(t => !(t.Attribute("Filename")?.Value ?? "<").StartsWith('<') && t.Element("Contents.") is { } c && c.Value.Trim().Length > 0)
            .ToList() ?? [];
        var names = contents.Select(t => t.Attribute("Filename")!.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count != 1)
        {
            throw new ConfigurationReadException(names.Count == 0 ? "NO_TEMPLATE" : "NOT_SUPPORTED",
                names.Count == 0 ? $"The format in '{file}' holds no template file." : $"The format in '{file}' holds more than one template file: {string.Join(", ", names)}.");
        }

        if (!string.Equals(Path.GetExtension(names[0]), Path.GetExtension(templateFile), StringComparison.OrdinalIgnoreCase))
        {
            throw new ConfigurationReadException("INVALID_TEMPLATE", $"The template is a {Path.GetExtension(names[0])} file, not {Path.GetExtension(templateFile)}.");
        }

        var bytes = File.ReadAllBytes(templateFile);
        var base64 = Convert.ToBase64String(bytes);
        foreach (var t in contents)
        {
            t.Element("Contents.")!.Value = base64;
        }

        var settings = new System.Xml.XmlWriterSettings { Indent = true, IndentChars = "  ", Encoding = new System.Text.UTF8Encoding(false) };
        using (var writer = System.Xml.XmlWriter.Create(file, settings))
        {
            doc.Save(writer);
        }

        return new
        {
            file = Path.GetFullPath(file), template = names[0], versions = contents.Count, bytes = bytes.Length,
            next = "Run 'd365fo-er validate' on the file. ER does not import a version it already has: import this file only if this version is not in ER yet.",
        };
    }

    private static XDocument Load(string file)
    {
        if (!File.Exists(file))
        {
            throw new ConfigurationReadException("FILE_NOT_FOUND", $"File '{file}' does not exist.");
        }

        try
        {
            return XDocument.Load(file);
        }
        catch (System.Xml.XmlException ex)
        {
            throw new ConfigurationReadException("NOT_XML", $"File '{file}' is not XML: {ex.Message}");
        }
    }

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
            List<string> notFilled = [];
            if (placeholders && paths[i].EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
            {
                (bytes, filled, notFilled) = Scaffolding.WordPlaceholders.Fill(bytes, Scaffolding.WordPlaceholders.WrittenElements(doc, version));
            }

            File.WriteAllBytes(paths[i], bytes);
            written.Add(new
            {
                file = paths[i], template = templates[i].FileName, bytes = bytes.Length, placeholdersFilled = filled,
                placeholdersNotFilled = notFilled.Distinct().Order(StringComparer.Ordinal).ToList(),
            });
        }

        return new
        {
            configuration = name,
            templates = written,
            next = "Edit the template in Word, keeping the content controls, then load it in the ER format designer (Attachments).",
        };
    }
}
