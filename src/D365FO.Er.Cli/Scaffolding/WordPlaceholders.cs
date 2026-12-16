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

    /// <summary>The template with sample values, and the number of controls filled.</summary>
    public static (byte[] Docx, int Filled) Fill(byte[] docx)
    {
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
            return (docx, 0);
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

        return (output.ToArray(), filled);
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
