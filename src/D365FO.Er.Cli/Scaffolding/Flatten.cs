using System.Collections.Immutable;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using D365FO.Er.Cli.Configurations;

namespace D365FO.Er.Cli.Scaffolding;

/// <summary>One format to flatten: its file and the name of the new configuration.</summary>
public sealed record FlattenFormat(string File, string Name, string? DocumentType);

/// <summary>
/// What 'scaffold flatten' copies: a data model, one model mapping component of a mapping
/// configuration, and the formats that use them. Paths are relative to the spec file.
/// </summary>
/// <example>
/// {
///   "model":   { "file": "Invoice model.xml", "name": "Sales invoice model" },
///   "mapping": { "file": "Invoice model mapping.xml", "component": "Sales invoice", "name": "Sales invoice mapping" },
///   "formats": [ { "file": "Sales invoice.xml", "name": "Sales invoice (Word)" } ],
///   "removeEmbeddedFonts": true,
///   "labels": { "languages": [ "en-us", "sv" ], "model": false }
/// }
/// </example>
public sealed record FlattenSpec(
    string ModelFile,
    string ModelName,
    string MappingFile,
    string? MappingComponent,
    string MappingName,
    IReadOnlyList<FlattenFormat> Formats,
    bool RemoveEmbeddedFonts,
    IReadOnlyList<string>? Languages = null,
    bool ModelLabels = true,
    bool Placeholders = false)
{
    public static FlattenSpec Load(string path)
    {
        if (!System.IO.File.Exists(path))
        {
            throw new ScaffoldException("FILE_NOT_FOUND", $"Spec file '{path}' does not exist.");
        }

        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        try
        {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(path));
            return Parse(doc.RootElement, folder);
        }
        catch (JsonException ex)
        {
            throw new ScaffoldException("INVALID_SPEC", $"The spec is not valid JSON: {ex.Message}");
        }
    }

    public static FlattenSpec Parse(JsonElement root, string folder)
    {
        string Text(JsonElement e, string name, string at) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(v.GetString())
                ? v.GetString()!.Trim()
                : throw new ScaffoldException("INVALID_SPEC", $"{at} needs \"{name}\".");
        string? Optional(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        string FilePath(string file) => Path.GetFullPath(Path.Combine(folder, file));

        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new ScaffoldException("INVALID_SPEC", "The spec must be a JSON object with \"model\", \"mapping\" and \"formats\".");
        }

        var model = root.TryGetProperty("model", out var m) ? m : default;
        var mapping = root.TryGetProperty("mapping", out var mp) ? mp : default;
        if (!root.TryGetProperty("formats", out var formats) || formats.ValueKind != JsonValueKind.Array || formats.GetArrayLength() == 0)
        {
            throw new ScaffoldException("INVALID_SPEC", "The spec needs \"formats\": a list of { \"file\", \"name\" }.");
        }

        var list = formats.EnumerateArray()
            .Select((f, i) => new FlattenFormat(FilePath(Text(f, "file", $"formats[{i}]")), Text(f, "name", $"formats[{i}]"),
                Optional(f, "documentType")))
            .ToList();
        var names = new[] { Text(model, "name", "\"model\""), Text(mapping, "name", "\"mapping\"") }.Concat(list.Select(f => f.Name)).ToList();
        if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Count)
        {
            throw new ScaffoldException("INVALID_SPEC", "Each new configuration needs its own name.");
        }

        var labels = root.TryGetProperty("labels", out var l) && l.ValueKind == JsonValueKind.Object ? l : default;
        List<string>? languages = null;
        if (labels.ValueKind == JsonValueKind.Object && labels.TryGetProperty("languages", out var langs))
        {
            languages = langs.ValueKind == JsonValueKind.Array && langs.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(x.GetString()))
                && langs.GetArrayLength() > 0
                ? langs.EnumerateArray().Select(x => x.GetString()!.Trim()).ToList()
                : throw new ScaffoldException("INVALID_SPEC", "\"labels\".\"languages\" must be a list of language IDs, such as [ \"en-us\" ].");
        }

        var modelLabels = labels.ValueKind != JsonValueKind.Object || !labels.TryGetProperty("model", out var ml) || ml.ValueKind != JsonValueKind.False;

        return new FlattenSpec(
            FilePath(Text(model, "file", "\"model\"")), Text(model, "name", "\"model\""),
            FilePath(Text(mapping, "file", "\"mapping\"")), mapping.ValueKind == JsonValueKind.Object ? Optional(mapping, "component") : null,
            Text(mapping, "name", "\"mapping\""), list,
            !(root.TryGetProperty("removeEmbeddedFonts", out var fonts) && fonts.ValueKind == JsonValueKind.False),
            languages, modelLabels,
            root.TryGetProperty("placeholders", out var ph) && ph.ValueKind == JsonValueKind.True);
    }
}

public static partial class Scaffolder
{
    [GeneratedRegex(@"GER_LABEL:([A-Za-z0-9_]+)")]
    private static partial Regex LabelRef();

    // Attributes that hold a data source path in a model mapping or format mapping.
    private static readonly string[] PathAttributes = ["ItemPath", "ListToGroup", "FieldPath"];

    /// <summary>
    /// Copies a model, one of its model mappings and the formats that use them into new
    /// configurations that are not derived from anything. The model keeps only the records,
    /// fields and enums that the formats use; the mapping keeps only the bindings for those
    /// fields and the data sources that the bindings need. Formats keep all their content.
    /// </summary>
    /// <param name="fileOf">Finds the file of a configuration version (the index), for labels of parent configurations.</param>
    public static object Flatten(ScaffoldOptions o, FlattenSpec spec, Func<string, int?, string?>? fileOf)
    {
        // ---- read the sources
        var modelDoc = Load(spec.ModelFile);
        var modelVersion = modelDoc.Root!.Element("Contents.")?.Elements("ERDataModelVersion").FirstOrDefault();
        var model = (modelVersion is null ? null : Decompiler.Inner(modelVersion))
            ?? throw new ScaffoldException("NOT_A_DATA_MODEL", $"File '{spec.ModelFile}' is not an exported ER data model configuration.");
        var oldModelId = Ref(Attr(model, "ID."))!;

        var mappingDoc = Load(spec.MappingFile);
        var mappingVersions = mappingDoc.Root!.Element("Contents.")?.Elements("ERModelMappingVersion").ToList() ?? [];
        var candidates = mappingVersions.Select(v => (Version: v, Inner: Decompiler.Inner(v)))
            .Where(x => x.Inner is not null && Ref(Attr(x.Inner, "Model")) == oldModelId)
            .Where(x => spec.MappingComponent is null || string.Equals(Attr(x.Inner, "Name"), spec.MappingComponent, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (candidates.Count != 1)
        {
            var all = string.Join(", ", mappingVersions.Select(v => $"'{Attr(Decompiler.Inner(v), "Name")}'"));
            throw new ScaffoldException(candidates.Count == 0 ? "MAPPING_NOT_FOUND" : "MAPPING_REQUIRED",
                $"Name one model mapping of this data model with \"component\". The file has: {all}.");
        }

        var oldMapping = candidates[0].Inner!;
        var root = Attr(oldMapping, "DataContainerDescriptor")
            ?? throw new ScaffoldException("NOT_SUPPORTED", "The model mapping has no root record (DataContainerDescriptor).");

        var formats = spec.Formats.Select(f => (Spec: f, Doc: Load(f.File))).ToList();

        // ---- what the formats use: model paths below the model data source
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (f, doc) in formats)
        {
            var modelSources = doc.Descendants("ERModelDataSourceHandler")
                .Where(h => Ref(Attr(h, "ModelGuid")) == oldModelId && Attr(h, "DataContainerDescriptorName") is { } r
                    && r.Equals(root, StringComparison.OrdinalIgnoreCase))
                .Select(DataSourcePath)
                .OfType<string>()
                .ToList();
            if (modelSources.Count == 0)
            {
                throw new ScaffoldException("MODEL_NOT_USED",
                    $"Format '{f.File}' has no data source for record '{root}' of this data model.");
            }

            foreach (var path in doc.Descendants().Attributes("ItemPath").Select(a => a.Value))
            {
                foreach (var source in modelSources.Where(s => path.StartsWith(s + "/", StringComparison.Ordinal)))
                {
                    used.Add(path[(source.Length + 1)..]);
                }
            }
        }

        // ---- the model: keep the records, fields and enums that are used
        var descriptors = (model.Element("Contents.")?.Elements("ERDataContainerDescriptor") ?? [])
            .GroupBy(d => Attr(d, "Name") ?? "", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        if (!descriptors.ContainsKey(root))
        {
            throw new ScaffoldException("ROOT_NOT_FOUND", $"The data model has no record '{root}'.");
        }

        var prefixes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var u in used)
        {
            for (var cut = u.IndexOf('/'); cut > 0; cut = u.IndexOf('/', cut + 1))
            {
                prefixes.Add(u[..cut]);
            }
        }

        bool Covered(string path) => used.Contains(path) || prefixes.Contains(path);
        var keep = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var enums = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Walk(string record, string prefix, int depth, ImmutableStack<string> seen)
        {
            if (depth > MaxDepth || !descriptors.TryGetValue(record, out var d))
            {
                return;
            }

            if (!keep.TryGetValue(record, out var fields))
            {
                keep[record] = fields = new HashSet<string>(StringComparer.Ordinal);
            }

            foreach (var item in d.Element("Contents.")?.Elements("ERDataContainerDescriptorItem") ?? [])
            {
                var name = Attr(item, "Name") ?? "";
                var path = prefix + name.Replace("/", "\\/");
                if (!Covered(path))
                {
                    continue;
                }

                fields.Add(name);
                if (Attr(item, "TypeDescriptor") is { } of && descriptors.TryGetValue(of, out var target))
                {
                    if (Attr(target, "IsEnum") == "1")
                    {
                        enums.Add(of);
                    }
                    else if (!seen.Contains(of))
                    {
                        Walk(of, path + "/", depth + 1, seen.Push(of));
                    }
                }
            }
        }

        Walk(root, "", 1, ImmutableStack<string>.Empty.Push(root));

        // ---- the mapping: bindings for used fields, and the data sources they need
        var mapping = new XElement(oldMapping);
        mapping.Attributes("Base").Remove();
        var bindingsBefore = mapping.Element("Binding")?.Descendants("ERDataContainerPathBinding").Count() ?? 0;
        foreach (var b in mapping.Descendants("ERDataContainerPathBinding").Where(b => !Covered(Attr(b, "Path") ?? "")).ToList())
        {
            b.Remove();
        }

        var keptBindings = mapping.Descendants("ERDataContainerPathBinding").ToList();
        var byPath = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var item in mapping.Element("Datasource")?.Descendants("ERModelItemDefinition") ?? [])
        {
            if (DataSourcePath(item) is { } path)
            {
                byPath.TryAdd(path, item);
            }
        }

        var topNames = byPath.Keys.Where(p => !p.Contains('/')).ToList();
        string? Longest(string path)
        {
            var parts = path.Split('/');
            for (var n = parts.Length; n > 0; n--)
            {
                var candidate = string.Join('/', parts.Take(n));
                if (byPath.ContainsKey(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        IEnumerable<string> Needs(XElement e)
        {
            foreach (var a in e.DescendantsAndSelf().Attributes().Where(a => PathAttributes.Contains(a.Name.LocalName)))
            {
                if (Longest(a.Value) is { } p)
                {
                    yield return p;
                }
            }

            // A formula whose text names a data source that its stored tree does not.
            foreach (var text in e.DescendantsAndSelf().Attributes("ExpressionAsString").Select(a => a.Value))
            {
                foreach (var name in topNames.Where(n => NamesDataSource(text, n)))
                {
                    yield return name;
                }
            }
        }

        var needed = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>(keptBindings.SelectMany(Needs));
        while (stack.TryPop(out var path))
        {
            if (!needed.Add(path))
            {
                continue;
            }

            var cut = path.LastIndexOf('/');
            if (cut > 0 && Longest(path[..cut]) is { } parentPath)
            {
                stack.Push(parentPath);
            }

            foreach (var next in Needs(byPath[path]))
            {
                stack.Push(next);
            }
        }

        foreach (var item in byPath.Where(x => !needed.Contains(x.Key)).Select(x => x.Value))
        {
            item.Remove();
        }

        foreach (var cache in mapping.Descendants("ERPathToCache").Where(c => Longest(Attr(c, "Path") ?? "") is not { } p || !needed.Contains(p)).ToList())
        {
            cache.Remove();
        }

        // Model enums that the kept data sources of the mapping and the formats name.
        foreach (var h in mapping.Descendants("ERModelEnumDataSourceHandler").Concat(formats.SelectMany(f => f.Doc.Descendants("ERModelEnumDataSourceHandler"))))
        {
            if (Ref(Attr(h, "ModelGuid")) == oldModelId && Attr(h, "ModelEnumName") is { } e && descriptors.ContainsKey(e))
            {
                enums.Add(e);
            }
        }

        // ---- write the model
        var newModelId = NewId();
        var newModel = new XElement("ERDataModel", new XAttribute("ID.", newModelId));
        foreach (var a in model.Attributes().Where(a => a.Name.LocalName is not ("ID." or "Base" or "Name")))
        {
            newModel.Add(new XAttribute(a));
        }

        newModel.SetAttributeValue("Name", spec.ModelName);
        var keptDescriptors = new List<XElement>();
        var fieldCount = 0;
        foreach (var d in model.Element("Contents.")!.Elements("ERDataContainerDescriptor"))
        {
            var name = Attr(d, "Name") ?? "";
            if (Attr(d, "IsEnum") == "1")
            {
                if (enums.Contains(name))
                {
                    keptDescriptors.Add(new XElement(d));
                }

                continue;
            }

            if (!keep.TryGetValue(name, out var fields) || fields.Count == 0)
            {
                continue;
            }

            var copy = new XElement(d);
            copy.Attributes("IsRoot").Remove();
            if (name.Equals(root, StringComparison.OrdinalIgnoreCase))
            {
                copy.SetAttributeValue("IsRoot", "1");
            }

            foreach (var item in copy.Descendants("ERDataContainerDescriptorItem").Where(i => !fields.Contains(Attr(i, "Name") ?? "")).ToList())
            {
                item.Remove();
            }

            fieldCount += fields.Count;
            keptDescriptors.Add(copy);
        }

        newModel.Add(new XElement("Contents.", keptDescriptors));
        var captionsRemoved = 0;
        if (!spec.ModelLabels)
        {
            // Captions and descriptions show only in the ER designer. Enum value labels stay:
            // a format can print them.
            var shown = newModel.DescendantsAndSelf()
                .Where(e => !e.AncestorsAndSelf("ERDataContainerDescriptor").Any(d => Attr(d, "IsEnum") == "1")
                    || e.Name.LocalName == "ERDataContainerDescriptor")
                .Attributes().Where(a => a.Name.LocalName is "Label" or "Description" && LabelRef().IsMatch(a.Value)).ToList();
            captionsRemoved = shown.Count;
            shown.Remove();
        }

        var modelLabels = CopyLabels(modelDoc, newModel, fileOf, spec.Languages);
        var newModelRef = newModelId.Trim('{', '}');

        // ---- write the mapping
        var newMappingId = NewId();
        PointAtModel(mapping, oldModelId, newModelRef);
        mapping.SetAttributeValue("ID.", newMappingId);
        mapping.SetAttributeValue("Model", newModelId);
        mapping.SetAttributeValue("ModelName", spec.ModelName);
        mapping.SetAttributeValue("ModelVersion", newModelId + ",1");
        mapping.SetAttributeValue("Name", spec.MappingName);
        var mappingLabels = CopyLabels(mappingDoc, mapping, fileOf, spec.Languages);

        // ---- the formats
        var newFormats = new List<(FlattenFormat Spec, List<XElement> Versions, string? DocumentType, (List<XElement> Labels, List<string> Missing) Labels, long FontBytes)>();
        foreach (var (f, doc) in formats)
        {
            var versions = doc.Root!.Element("Contents.")?.Elements()
                .Where(v => v.Name.LocalName is "ERFormatVersion" or "ERFormatMappingVersion").ToList() ?? [];
            var ids = versions.ToDictionary(v => Ref(Attr(v, "ID."))!, _ => NewId().Trim('{', '}'), StringComparer.OrdinalIgnoreCase);
            var newVersions = new List<XElement>();
            long fontBytes = 0;
            foreach (var v in versions)
            {
                var copy = new XElement(v);
                copy.Elements("Delta").Remove();
                var inner = Decompiler.Inner(copy)!;
                inner.Attributes("Base").Remove();
                Renumber(copy, ids);
                PointAtModel(copy, oldModelId, newModelRef);
                SetAttr(copy, "ID.", Attr(inner, "ID.") + ",1");
                SetAttr(copy, "Number", "1");
                SetAttr(copy, "DateTime", Now());
                SetAttr(copy, "Description", o.Description ?? "Flattened by d365fo-er scaffold");
                SetAttr(inner, "Name", f.Name);
                var removeFonts = spec.RemoveEmbeddedFonts && !o.KeepEmbeddedFonts;
                if (removeFonts || spec.Placeholders)
                {
                    foreach (var contents in copy.Descendants("ERTextFormatExcelTemplate").Elements("Contents.")
                                 .Where(c => (Attr(c.Parent, "Filename") ?? "").EndsWith(".docx", StringComparison.OrdinalIgnoreCase) && c.Value.Length > 0)
                                 .ToList())
                    {
                        var (docx, removed) = removeFonts
                            ? EmbeddedFonts.Remove(Convert.FromBase64String(contents.Value))
                            : (Convert.FromBase64String(contents.Value), 0L);
                        if (spec.Placeholders)
                        {
                            docx = WordPlaceholders.Fill(docx, WordPlaceholders.WrittenElements(doc, v)).Docx;
                        }

                        contents.Value = Convert.ToBase64String(docx);
                        fontBytes += removed;
                    }
                }

                newVersions.Add(copy);
            }

            var documentType = f.DocumentType ?? doc.Descendants("ERBusinessDocumentTypeTag").Select(t => Attr(t, "TagId")).FirstOrDefault();
            newFormats.Add((f, newVersions, documentType, CopyLabels(doc, new XElement("all", newVersions.Select(v => new XElement(v))), fileOf, spec.Languages), fontBytes));
        }

        // ---- write: only now, so that an error above leaves no files behind
        var modelFile = Write(o with { Name = spec.ModelName, DocumentType = null }, null, modelLabels.Labels,
            [Version("ERDataModelVersion", "Model", newModelId, newModel, o)]);
        var modelParent = new ParentInfo(modelFile.Id.ToUpperInvariant(), spec.ModelName, 1, "1");
        var mappingFile = Write(o with { Name = spec.MappingName, DocumentType = null }, modelParent, mappingLabels.Labels,
            [Version("ERModelMappingVersion", "Mapping", newMappingId, mapping, o)]);
        var written = new List<object>();
        foreach (var (f, versions, documentType, labels, fontBytes) in newFormats)
        {
            var file = Write(o with { Name = f.Name, DocumentType = documentType }, modelParent, labels.Labels, versions);
            written.Add(new
            {
                file = file.Path, name = f.Name, id = file.Id, documentType, labels = labels.Labels.Count,
                labelsNotFound = labels.Missing, embeddedFontBytesRemoved = fontBytes,
            });
        }

        return new
        {
            model = new
            {
                file = modelFile.Path, name = spec.ModelName, id = modelFile.Id, root,
                records = keptDescriptors.Count - enums.Count, enums = enums.Count, fields = fieldCount,
                modelPathsUsed = used.Count, labels = modelLabels.Labels.Count, labelsNotFound = modelLabels.Missing,
                labelReferencesRemoved = captionsRemoved,
            },
            mapping = new
            {
                file = mappingFile.Path, name = spec.MappingName, id = mappingFile.Id,
                bindings = keptBindings.Count, bindingsBefore,
                dataSources = needed.Count, dataSourcesBefore = byPath.Count, labels = mappingLabels.Labels.Count,
                labelsNotFound = mappingLabels.Missing,
            },
            formats = written,
            languages = spec.Languages ?? (IReadOnlyList<string>)["all"],
            provider = o.Provider,
            status = o.Status == "draft" ? "Draft" : "Completed",
            note = "labelsNotFound lists labels that the source refers to but that none of its configurations (through the index) holds. They stay references, as in the source.",
            next = "Run 'd365fo-er validate' on each file (with the folder in the index), then import the model, the mapping and the formats in that order.",
        };
    }

    /// <summary>The path of a data source (ParentPath/Name) from its handler or item definition.</summary>
    private static string? DataSourcePath(XElement e)
    {
        var item = e.AncestorsAndSelf("ERModelItemDefinition").FirstOrDefault();
        var name = item?.Element("ValueDefinition")?.Element("ERModelItemValueDefinition") is { } v ? Attr(v, "Name") : null;
        if (name is null)
        {
            return null;
        }

        var parent = Attr(item, "ParentPath");
        return string.IsNullOrEmpty(parent) ? name : parent + "/" + name;
    }

    private static bool NamesDataSource(string text, string name)
    {
        var at = 0;
        while ((at = text.IndexOf(name, at, StringComparison.Ordinal)) >= 0)
        {
            var before = at == 0 ? ' ' : text[at - 1];
            var end = at + name.Length;
            var after = end < text.Length ? text[end] : ' ';
            if (!char.IsLetterOrDigit(before) && before is not ('_' or '$') && !char.IsLetterOrDigit(after) && after != '_')
            {
                return true;
            }

            at = end;
        }

        return false;
    }

    /// <summary>A GUID without braces, upper case, from "{guid}", "{guid},N" or "guid".</summary>
    private static string? Ref(string? value) =>
        value is null ? null : GuidRef().Match(value) is { Success: true } m ? m.Groups[1].Value.ToUpperInvariant() : null;

    /// <summary>Points model data sources and model enum data sources at the new model, version 1.</summary>
    private static void PointAtModel(XElement e, string oldModelId, string newModelId)
    {
        foreach (var h in e.DescendantsAndSelf().Where(x => Ref(Attr(x, "ModelGuid")) == oldModelId).ToList())
        {
            h.SetAttributeValue("ModelGuid", "{" + newModelId.ToLowerInvariant() + "}");
            if (h.Attribute("RevisionNumber") is not null)
            {
                h.SetAttributeValue("RevisionNumber", "1");
            }
        }
    }

    /// <summary>
    /// The labels (all languages) that <paramref name="content"/> refers to, from the source
    /// configuration and, through the index, its parents. The nearest configuration wins.
    /// </summary>
    private static (List<XElement> Labels, List<string> Missing) CopyLabels(
        XDocument doc, XElement content, Func<string, int?, string?>? fileOf, IReadOnlyList<string>? languages)
    {
        var wanted = content.DescendantsAndSelf().Attributes()
            .SelectMany(a => LabelRef().Matches(a.Value).Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        var found = new Dictionary<(string Id, string Language), string>();
        var missing = new HashSet<string>(wanted, StringComparer.Ordinal);
        var current = doc;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var depth = 0; current is not null && depth < 12 && missing.Count > 0; depth++)
        {
            var solution = current.Root!.Element("Solution")?.Element("ERSolution");
            foreach (var label in solution?.Element("Labels")?.Descendants("ERLabel") ?? [])
            {
                if (Attr(label, "LabelId") is { } id && wanted.Contains(id) && Attr(label, "LanguageId") is { } language
                    && (languages is null || languages.Contains(language, StringComparer.OrdinalIgnoreCase)))
                {
                    found.TryAdd((id, language), Attr(label, "LabelValue") ?? "");
                }
            }

            var have = found.Keys.Select(k => k.Id).ToHashSet(StringComparer.Ordinal);
            missing.RemoveWhere(have.Contains);
            var parent = Attr(solution, "Base");
            current = null;
            if (parent is not null && fileOf is not null && Ref(parent) is { } parentId && seen.Add(parentId))
            {
                var version = int.TryParse(parent.Split(',').ElementAtOrDefault(1), out var n) ? n : (int?)null;
                if ((fileOf("{" + parentId + "}", version) ?? fileOf("{" + parentId + "}", null)) is { } parentFile && System.IO.File.Exists(parentFile))
                {
                    current = Load(parentFile);
                }
            }
        }

        // A label that no configuration of the chain holds stays a reference, as in the source.
        return (found.OrderBy(x => x.Key.Id, StringComparer.Ordinal).ThenBy(x => x.Key.Language, StringComparer.Ordinal)
            .Select(x => El("ERLabel", ("LabelId", x.Key.Id), ("LabelValue", x.Value), ("LanguageId", x.Key.Language)))
            .ToList(), missing.Order(StringComparer.Ordinal).ToList());
    }
}

/// <summary>Removes the fonts that Word embeds in a .docx ("Embed fonts in the file").</summary>
public static class EmbeddedFonts
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";

    /// <summary>The .docx without embedded fonts, and the number of bytes of font data removed.</summary>
    public static (byte[] Docx, long Removed) Remove(byte[] docx)
    {
        using var input = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read);
        const string relsName = "word/_rels/fontTable.xml.rels";
        var fontParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (input.GetEntry(relsName) is { } rels)
        {
            foreach (var r in Read(rels).Root!.Elements(Rel + "Relationship"))
            {
                if ((r.Attribute("Type")?.Value ?? "").EndsWith("/font", StringComparison.Ordinal) && r.Attribute("Target")?.Value is { } target)
                {
                    fontParts.Add(target.StartsWith('/') ? target.TrimStart('/') : "word/" + target);
                }
            }
        }

        if (fontParts.Count == 0)
        {
            return (docx, 0);
        }

        long removed = 0;
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in input.Entries)
            {
                if (fontParts.Contains(entry.FullName))
                {
                    removed += entry.Length;
                    continue;
                }

                if (entry.FullName == relsName)
                {
                    continue;
                }

                var changed = entry.FullName switch
                {
                    "word/fontTable.xml" => Edit(Read(entry), d => d.Descendants().Where(e => e.Name.Namespace == W
                        && e.Name.LocalName is "embedRegular" or "embedBold" or "embedItalic" or "embedBoldItalic").Remove()),
                    "word/settings.xml" => Edit(Read(entry), d => d.Descendants().Where(e => e.Name.Namespace == W
                        && e.Name.LocalName is "embedTrueTypeFonts" or "embedSystemFonts" or "saveSubsetFonts").Remove()),
                    "[Content_Types].xml" => Edit(Read(entry), d => d.Root!.Elements().Where(e =>
                        (e.Name == Types + "Default" && string.Equals(e.Attribute("Extension")?.Value, "odttf", StringComparison.OrdinalIgnoreCase))
                        || (e.Name == Types + "Override" && fontParts.Contains((e.Attribute("PartName")?.Value ?? "").TrimStart('/')))).Remove()),
                    _ => null,
                };

                var target = zip.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                using var to = target.Open();
                if (changed is not null)
                {
                    changed.Save(to, SaveOptions.DisableFormatting);
                }
                else
                {
                    using var from = entry.Open();
                    from.CopyTo(to);
                }
            }
        }

        return (output.ToArray(), removed);
    }

    private static XDocument Read(ZipArchiveEntry entry)
    {
        using var s = entry.Open();
        return XDocument.Load(s);
    }

    private static XDocument Edit(XDocument d, Action<XDocument> change)
    {
        change(d);
        return d;
    }
}
