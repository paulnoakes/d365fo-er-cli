using System.IO.Compression;
using System.Xml.Linq;

namespace D365FO.Er.Cli.Scaffolding;

/// <summary>
/// Puts sample values in the bound content controls of an existing Word template, so that
/// the layout can be edited in Word with text in place. ER replaces the custom XML part at
/// run time, so the samples do not reach a document.
/// </summary>
public static class WordPlaceholders
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    /// <summary>
    /// The custom XML element names that ER writes on every run of a format version: cells
    /// (and ranges) with a value binding and no Enabled binding. A control bound to any other
    /// element keeps what the template holds, so a sample value there would be printed.
    /// </summary>
    public static HashSet<string> WrittenElements(XDocument file, XElement formatVersion)
    {
        var properties = file.Descendants("ERFormatComponentPropertyBinding")
            .GroupBy(b => (b.Attribute("Component")?.Value ?? "").ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.Select(b => b.Attribute("PropertyName")?.Value ?? "Value").ToHashSet(StringComparer.Ordinal));
        var cells = formatVersion.Descendants().Where(e => e.Name.LocalName is "ERTextFormatExcelCell" or "ERTextFormatExcelRange")
            .Where(e => e.Attribute("ExcelRange") is not null)
            .GroupBy(e => e.Attribute("ExcelRange")!.Value, StringComparer.Ordinal);
        var written = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cell in cells)
        {
            var bound = cell.Select(e => properties.GetValueOrDefault((e.Attribute("ID.")?.Value ?? "").ToLowerInvariant()) ?? []).ToList();
            if (bound.Any(p => p.Contains("Value")) && !bound.Any(p => p.Contains("Enabled")))
            {
                written.Add(cell.Key);
            }
        }

        return written;
    }

    /// <summary>
    /// The template with sample values, the number of controls filled, and the bound
    /// controls left as they are because ER does not always write their element
    /// (<paramref name="written"/>, when given, lists the elements that it does write).
    /// </summary>
    public static (byte[] Docx, int Filled, List<string> Skipped) Fill(byte[] docx, ISet<string>? written = null)
    {
        var skipped = new List<string>();
        using var input = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read);
        var parts = input.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(e => e.FullName, Read, StringComparer.Ordinal);
        var data = parts.Where(p => p.Key.StartsWith("customXml/item", StringComparison.Ordinal) && !p.Key.Contains("Props", StringComparison.Ordinal))
            .Select(p => p.Value).OfType<XDocument>().ToList();
        var changed = new HashSet<string>(StringComparer.Ordinal);
        var filled = 0;

        foreach (var (name, doc) in parts.Where(p => p.Key.StartsWith("word/", StringComparison.Ordinal) && p.Value is not null).ToList())
        {
            foreach (var sdt in doc!.Descendants(W + "sdt").ToList())
            {
                var pr = sdt.Element(W + "sdtPr");
                var binding = pr?.Element(W + "dataBinding")?.Attribute(W + "xpath")?.Value;
                if (pr is null || binding is null || pr.Element(W + "picture") is not null || sdt.Element(W + "sdtContent") is not { } content
                    || content.Descendants(W + "sdt").Any())
                {
                    continue;
                }

                var steps = binding.Split('/', StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s[(s.IndexOf(':') + 1)..].Split('[')[0]).ToList();
                if (steps.Count == 0 || Find(data, steps) is not { } element || element.HasElements)
                {
                    continue;
                }

                if (written is not null && !written.Contains(steps[^1]))
                {
                    skipped.Add(steps[^1]);
                    continue;
                }

                var sample = "[" + Scaffolder.Label(steps[^1].Contains('_') ? steps[^1][(steps[^1].IndexOf('_') + 1)..] : steps[^1]) + "]";
                if (string.IsNullOrWhiteSpace(element.Value))
                {
                    element.Value = sample;
                    changed.Add(DataPart(parts, element.Document!));
                }

                pr.Elements(W + "showingPlcHdr").Remove();
                var texts = content.Descendants(W + "t").ToList();
                if (texts.Count == 0)
                {
                    var run = new XElement(W + "r", new XElement(W + "t", element.Value));
                    (content.Descendants(W + "p").FirstOrDefault() ?? content).Add(run);
                }
                else
                {
                    texts[0].Value = element.Value;
                    texts.Skip(1).ToList().ForEach(t => t.Value = "");
                }

                content.Descendants(W + "rStyle").Where(s => s.Attribute(W + "val")?.Value == "PlaceholderText").Remove();
                changed.Add(name);
                filled++;
            }
        }

        if (filled == 0)
        {
            return (docx, 0, skipped);
        }

        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in input.Entries)
            {
                using var to = zip.CreateEntry(entry.FullName, CompressionLevel.Optimal).Open();
                if (changed.Contains(entry.FullName))
                {
                    parts[entry.FullName]!.Save(to, SaveOptions.DisableFormatting);
                }
                else
                {
                    using var from = entry.Open();
                    from.CopyTo(to);
                }
            }
        }

        return (output.ToArray(), filled, skipped);
    }

    private static XElement? Find(IEnumerable<XDocument> data, List<string> steps)
    {
        foreach (var doc in data)
        {
            var e = doc.Root;
            if (e?.Name.LocalName != steps[0])
            {
                continue;
            }

            foreach (var step in steps.Skip(1))
            {
                e = e?.Elements().FirstOrDefault(c => c.Name.LocalName == step);
            }

            if (e is not null)
            {
                return e;
            }
        }

        return null;
    }

    private static string DataPart(Dictionary<string, XDocument?> parts, XDocument doc) =>
        parts.First(p => ReferenceEquals(p.Value, doc)).Key;

    private static XDocument? Read(ZipArchiveEntry entry)
    {
        try
        {
            using var s = entry.Open();
            return XDocument.Load(s, LoadOptions.PreserveWhitespace);
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }
}
