using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using D365FO.Er.Cli.Configurations;
using D365FO.Er.Cli.Index;
using D365FO.Er.Cli.Validation;

namespace D365FO.Er.Cli.Scaffolding;

/// <summary>Options for <see cref="Scaffolder.ModifyModel"/>.</summary>
/// <param name="Out">A file or a folder for the new version; null means the folder of the input file.</param>
/// <param name="Language">The language of label texts given as one text.</param>
/// <param name="Description">The description of the new version.</param>
/// <param name="DryRun">Apply and check the changes, but write nothing.</param>
/// <param name="Version">The configuration version to write; null means the input version + 1. It must be higher
/// than the input version. D365 makes draft n+1 when version n is completed, so the environment that owns the
/// configuration needs a version higher than its highest version, drafts included.</param>
public sealed record ModifyOptions(string? Out = null, string Language = "en-us", string? Description = null, bool DryRun = false, int? Version = null);

/// <summary>
/// Changes an existing configuration and writes the result as its next version: same
/// configuration and component GUIDs, configuration number n+1 (or the version asked for), the
/// changed component's number m+1, completed. The input file is never changed. See docs/design/modify.md.
/// </summary>
public static partial class Scaffolder
{
    private const string DefaultModifyDescription = "Changed by d365fo-er modify";

    public static object ModifyModel(string file, ModelChangeSpec spec, ModifyOptions o, ConfigurationIndex? index)
    {
        var doc = Load(file);
        var root = doc.Root!;
        var solution = root.Element("Solution")?.Element("ERSolution")
            ?? throw new ScaffoldException("NOT_ER_CONFIGURATION", $"File '{file}' has no ERSolution.");
        var solutionId = Attr(solution, "ID.") ?? "";
        var owned = solution.Element("Contents.")?.Elements("Ref.").Select(r => ComponentGuid(Attr(r, "ID."))).ToHashSet(StringComparer.OrdinalIgnoreCase)
            ?? [];
        var versions = root.Element("Contents.")?.Elements().Where(v => owned.Contains(ComponentGuid(Attr(v, "ID.")))).ToList() ?? [];

        if (versions.Count != 1 || versions[0].Name.LocalName != "ERDataModelVersion")
        {
            var kinds = string.Join(", ", versions.Select(v => v.Name.LocalName));
            throw new ScaffoldException("MODIFY_NOT_SUPPORTED",
                $"modify changes data model configurations for now. This file holds: {(kinds.Length == 0 ? "no components" : kinds)}.");
        }

        var modelVersion = versions[0];
        var model = modelVersion.Element("Model")?.Element("ERDataModel")
            ?? throw new ScaffoldException("NOT_ER_CONFIGURATION", "The data model version has no ERDataModel.");
        if (Attr(model, "Base") is not null)
        {
            throw new ScaffoldException("MODIFY_DERIVED",
                "This data model is derived from another one. modify cannot change a derived component yet, because the change must also " +
                "go into its delta. Make the change in the ER designer, or flatten the configuration first (scaffold flatten).");
        }

        var number = Number(root);
        if (o.Version is { } wanted && wanted <= number)
        {
            throw new ScaffoldException("INVALID_VERSION",
                $"--version must be higher than the version of the file ({number}). Give a version higher than every version " +
                "of this configuration in D365, drafts included.");
        }

        if (index is not null)
        {
            var newer = index.ConfigurationVersions(solutionId).Where(v => v > number).ToList();
            if (newer.Count > 0)
            {
                var newest = newer.Max()!.Value;
                throw new ScaffoldException("MODIFY_NOT_NEWEST",
                    $"The index has {newer.Count} newer version(s) of this configuration than the file (version {number}). " +
                    $"Change the newest one, version {newest}, so that the new version number is free: {index.FileOf(solutionId, newest)}",
                    new { newest, file = index.FileOf(solutionId, newest) });
            }
        }

        var edit = new ModelEdit(model, solution, o.Language);
        edit.Apply(spec);
        if (edit.Changes.Count == 0)
        {
            throw new ScaffoldException("NO_CHANGES", "The spec changes nothing: everything it adds is already in the model.");
        }

        // The next version: configuration n+1 (or --version), model component m+1. Tested on D365: a
        // component number equal to or above the number of a draft version is refused ("version is not
        // completed"); m+1 imports, with a warning when an older configuration version holds that
        // component number with other content.
        var now = Now();
        var description = o.Description ?? DefaultModifyDescription;
        var next = o.Version ?? number + 1;
        SetAttr(root, "Number", next.ToString(CultureInfo.InvariantCulture));
        SetAttr(root, "PublicVersionNumber", NextPublicVersion(Attr(root, "PublicVersionNumber"), next));
        SetAttr(root, "DateTime", now);
        SetAttr(root, "Description", description);
        SetAttr(root, "VersionStatus", "1");

        var componentNumber = Number(modelVersion) + 1;
        var modelId = ComponentGuid(Attr(modelVersion, "ID."));
        SetAttr(modelVersion, "ID.", $"{modelId},{componentNumber}");
        SetAttr(modelVersion, "Number", componentNumber.ToString(CultureInfo.InvariantCulture));
        SetAttr(modelVersion, "DateTime", now);
        SetAttr(modelVersion, "Description", description);

        var name = Attr(solution, "Name") ?? "Configuration";
        var target = ModifyOutputPath(file, o.Out, $"{SafeFileName(name)} {solutionId.Trim('{', '}')},{next}.xml");

        // Check the result as validate does; only issues that the input did not have count.
        var temp = Path.Combine(Path.GetTempPath(), $"d365fo-er-modify-{System.Guid.NewGuid():N}.xml");
        List<Issue> newIssues;
        try
        {
            Save(doc, temp);
            var options = new ValidateOptions(index, null, int.MaxValue);
            var before = Issues(Validator.Validate(file, options)).Select(Key).ToHashSet();
            newIssues = Issues(Validator.Validate(temp, options)).Where(i => !before.Contains(Key(i))).ToList();
        }
        finally
        {
            File.Delete(temp);
        }

        var errors = newIssues.Where(i => i.Severity == "error").ToList();
        if (errors.Count > 0)
        {
            throw new ScaffoldException("MODIFY_INVALID",
                $"The changed configuration has {errors.Count} new validation error(s). Nothing was written.",
                new { issues = errors, changes = edit.Changes });
        }

        if (!o.DryRun)
        {
            Save(doc, target);
        }

        var removed = edit.RemovedNames.ToList();
        var users = index?.ModelUsers(solutionId, modelId, removed);
        return new
        {
            file = o.DryRun ? null : target,
            dryRun = o.DryRun,
            configuration = new
            {
                name,
                id = solutionId,
                version = next,
                previousVersion = number,
                publicVersion = Attr(root, "PublicVersionNumber"),
                status = "Completed",
            },
            component = new { kind = "DataModel", id = modelId, name = Attr(model, "Name"), version = componentNumber },
            changes = edit.Changes,
            labelsAdded = edit.LabelsAdded,
            warnings = edit.Warnings.Concat(newIssues.Select(i => $"{i.Code}: {i.Message}")).ToList(),
            modelUsers = users?.Users,
            dependents = users?.UsingNames,
            nextSteps = "Run 'validate' on the new file and import it. The version must be higher than every version of this " +
                "configuration in D365, drafts included: completing version n in D365 makes draft n+1. If it is not, run modify again " +
                "with --version. Then change the mappings and formats in 'dependents': they use what was removed.",
        };
    }

    /// <summary>Sets an attribute and keeps the order the ER export uses: "ID." first, then by name.</summary>
    private static void SetSorted(XElement e, string name, string value)
    {
        e.SetAttributeValue(name, value);
        var attributes = e.Attributes().OrderBy(a => a.Name.LocalName == "ID." ? 0 : 1)
            .ThenBy(a => a.Name.LocalName, StringComparer.Ordinal).ToList();
        e.ReplaceAttributes(attributes);
    }

    private static string ComponentGuid(string? reference) => (reference ?? "").Split(',')[0].ToUpperInvariant();

    private static string NextPublicVersion(string? current, int next)
    {
        if (string.IsNullOrWhiteSpace(current))
        {
            return next.ToString(CultureInfo.InvariantCulture);
        }

        var parts = current.Split('.');
        parts[^1] = next.ToString(CultureInfo.InvariantCulture);
        return string.Join('.', parts);
    }

    private static string ModifyOutputPath(string input, string? output, string fileName)
    {
        string path;
        if (output is null)
        {
            path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(input))!, fileName));
        }
        else if (Directory.Exists(output) || output.EndsWith('/') || output.EndsWith('\\'))
        {
            Directory.CreateDirectory(output);
            path = Path.GetFullPath(Path.Combine(output, fileName));
        }
        else
        {
            path = Path.GetFullPath(output);
            var folder = Path.GetDirectoryName(path);
            if (folder is not null && !Directory.Exists(folder))
            {
                throw new ScaffoldException("FOLDER_NOT_FOUND", $"The folder '{folder}' does not exist.");
            }
        }

        if (string.Equals(path, Path.GetFullPath(input), StringComparison.OrdinalIgnoreCase))
        {
            throw new ScaffoldException("FILE_EXISTS", "modify does not write over its input file. Give another --out.");
        }

        return File.Exists(path)
            ? throw new ScaffoldException("FILE_EXISTS", $"'{path}' exists. Give another --out, or remove the file first.")
            : path;
    }

    private static void Save(XDocument doc, string path)
    {
        var settings = new XmlWriterSettings { Indent = true, IndentChars = "  ", Encoding = new UTF8Encoding(false) };
        using var writer = XmlWriter.Create(path, settings);
        doc.Save(writer);
    }

    /// <summary>The issues of a validate result (an anonymous object with an 'issues' list).</summary>
    private static IEnumerable<Issue> Issues(object result) =>
        (IEnumerable<Issue>?)result.GetType().GetProperty("issues")?.GetValue(result) ?? [];

    private static string Key(Issue i) => $"{i.Severity}|{i.Code}|{i.Component}|{i.Path}";

    /// <summary>The changes to one ERDataModel, applied in memory.</summary>
    private sealed class ModelEdit(XElement model, XElement solution, string language)
    {
        public List<object> Changes { get; } = [];

        public List<object> LabelsAdded { get; } = [];

        public List<string> Warnings { get; } = [];

        /// <summary>The paths and names that were removed, to look for their users.</summary>
        public HashSet<string> RemovedNames { get; } = new(StringComparer.OrdinalIgnoreCase);

        private List<XElement> Descriptors => model.Element("Contents.")?.Elements("ERDataContainerDescriptor").ToList() ?? [];

        public void Apply(ModelChangeSpec spec)
        {
            // Removals first, so that a spec can remove a field and add it again with another type.
            var hosted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in spec.RemoveFields)
            {
                RemoveItem(path, isEnum: false, "remove.fields", hosted);
            }

            foreach (var path in spec.RemoveEnumValues)
            {
                RemoveItem(path, isEnum: true, "remove.enumValues", hosted);
            }

            foreach (var name in spec.RemoveRecords)
            {
                RemoveDescriptor(name, isEnum: false, "remove.records", hosted);
            }

            foreach (var name in spec.RemoveEnums)
            {
                RemoveDescriptor(name, isEnum: true, "remove.enums", hosted);
            }

            RemoveOrphans(hosted);

            // New records and enums first, so that fields can refer to them.
            foreach (var r in spec.Records)
            {
                if (Find(r.Name, isEnum: false, $"records '{r.Name}'", required: false) is { } existing)
                {
                    if (r.Root && Attr(existing, "IsRoot") != "1")
                    {
                        SetSorted(existing, "IsRoot", "1");
                        Changes.Add(new { change = "setRoot", path = Attr(existing, "ID.") });
                    }
                }
                else
                {
                    AddDescriptor(r.Name, isEnum: false, r.Root);
                }
            }

            foreach (var e in spec.Enums)
            {
                if (Find(e.Name, isEnum: true, $"enums '{e.Name}'", required: false) is null)
                {
                    AddDescriptor(e.Name, isEnum: true, root: false);
                }
            }

            foreach (var r in spec.Records)
            {
                var record = Find(r.Name, isEnum: false, $"records '{r.Name}'", required: true)!;
                foreach (var f in r.Fields)
                {
                    AddField(record, f);
                }
            }

            foreach (var e in spec.Enums)
            {
                var enumeration = Find(e.Name, isEnum: true, $"enums '{e.Name}'", required: true)!;
                foreach (var v in e.Values)
                {
                    AddEnumValue(enumeration, v);
                }
            }

            foreach (var (path, label) in spec.Labels)
            {
                SetLabel(path, label);
            }
        }

        private void AddField(XElement record, FieldChange f)
        {
            var recordId = Attr(record, "ID.")!;
            var path = $"{recordId}/{f.Name}";
            string? typeDescriptor = null;
            if (f.Of is not null)
            {
                var isEnum = f.Type == 9;
                var of = Find(f.Of, isEnum, path, required: true)!;
                typeDescriptor = Attr(of, "ID.");
            }

            var existing = Items(record).FirstOrDefault(i => string.Equals(Attr(i, "Name"), f.Name, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                var sameType = Attr(existing, "Type") == f.Type.ToString(CultureInfo.InvariantCulture)
                    && string.Equals(Attr(existing, "TypeDescriptor"), typeDescriptor, StringComparison.OrdinalIgnoreCase);
                if (!sameType)
                {
                    throw new ScaffoldException("MODIFY_TYPE_CHANGE",
                        $"'{path}' exists with type {TypeName(int.TryParse(Attr(existing, "Type"), out var t) ? t : 0)}" +
                        $"{(Attr(existing, "TypeDescriptor") is { } td ? $" of '{td}'" : "")}. modify does not change the type of a field, " +
                        "because the bindings to it would break. Remove the field and add it with the new type, then fix its bindings.");
                }

                if (f.Label is not null)
                {
                    SetItemLabel(existing, path, f.Label);
                }

                return;
            }

            var item = El("ERDataContainerDescriptorItem", ("Label", f.Label is null ? null : LabelRef(f.Label, LabelId(recordId, f.Name))),
                ("Name", f.Name), ("Type", f.Type.ToString(CultureInfo.InvariantCulture)), ("TypeDescriptor", typeDescriptor));
            Insert(record, item);
            Changes.Add(new { change = "addField", path, type = TypeName(f.Type), of = typeDescriptor });
        }

        private void AddEnumValue(XElement enumeration, EnumValueChange v)
        {
            var enumId = Attr(enumeration, "ID.")!;
            var path = $"{enumId}/{v.Name}";
            var existing = Items(enumeration).FirstOrDefault(i => string.Equals(Attr(i, "Name"), v.Name, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                if (v.Label is not null)
                {
                    SetItemLabel(existing, path, v.Label);
                }

                return;
            }

            // Enum values keep their order: ER numbers them by position, so a new value goes last.
            var item = El("ERDataContainerDescriptorItem", ("Label", v.Label is null ? null : LabelRef(v.Label, LabelId(enumId, v.Name))), ("Name", v.Name));
            Contents(enumeration).Add(item);
            Changes.Add(new { change = "addEnumValue", path });
        }

        private void AddDescriptor(string name, bool isEnum, bool root)
        {
            if (Descriptors.Any(d => string.Equals(Attr(d, "ID."), name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ScaffoldException("MODIFY_EXISTS", $"The model already has a record or enum with the ID '{name}'.");
            }

            var descriptor = El("ERDataContainerDescriptor", ("ID.", name), ("IsEnum", isEnum ? "1" : null), ("IsRoot", root ? "1" : null), ("Name", name));
            Contents(model).Add(descriptor);
            Changes.Add(new { change = isEnum ? "addEnum" : "addRecord", path = name, root });
        }

        private void RemoveItem(string path, bool isEnum, string at, HashSet<string> hosted)
        {
            var (owner, itemName) = SplitPath(path, at);
            var descriptor = Find(owner, isEnum, $"{at} '{path}'", required: true)!;
            var item = Items(descriptor).FirstOrDefault(i => string.Equals(Attr(i, "Name"), itemName, StringComparison.OrdinalIgnoreCase))
                ?? throw new ScaffoldException("MODIFY_NOT_FOUND",
                    $"{at}: '{Attr(descriptor, "ID.")}' has no {(isEnum ? "value" : "field")} '{itemName}'.");
            if (isEnum && Items(descriptor).Count() == 1)
            {
                throw new ScaffoldException("MODIFY_EMPTY_ENUM", $"{at}: '{itemName}' is the last value of '{Attr(descriptor, "ID.")}'. Remove the enum instead.");
            }

            if (Attr(item, "IsTypeDescriptorHost") == "1" && Attr(item, "TypeDescriptor") is { } own)
            {
                hosted.Add(own);
            }

            var label = Attr(item, "Label");
            item.Remove();
            DropLabelIfUnused(label);
            var full = $"{Attr(descriptor, "ID.")}/{Attr(item, "Name")}";
            RemovedNames.Add(Attr(item, "Name")!);
            Changes.Add(new { change = isEnum ? "removeEnumValue" : "removeField", path = full });
        }

        private void RemoveDescriptor(string name, bool isEnum, string at, HashSet<string> hosted)
        {
            var descriptor = Find(name, isEnum, $"{at} '{name}'", required: true)!;
            var id = Attr(descriptor, "ID.")!;
            var users = UsersOf(id).Where(u => !u.Descriptor.Equals(descriptor)).Select(u => u.Path).ToList();
            if (users.Count > 0)
            {
                throw new ScaffoldException("MODIFY_IN_USE",
                    $"{at}: '{id}' is used by {string.Join(", ", users)}. Remove or change those fields first.");
            }

            foreach (var item in Items(descriptor).Where(i => Attr(i, "IsTypeDescriptorHost") == "1"))
            {
                if (Attr(item, "TypeDescriptor") is { } own)
                {
                    hosted.Add(own);
                }
            }

            var labels = Items(descriptor).Select(i => Attr(i, "Label")).Append(Attr(descriptor, "Label")).ToList();
            descriptor.Remove();
            foreach (var label in labels)
            {
                DropLabelIfUnused(label);
            }

            RemovedNames.Add(Attr(descriptor, "Name") ?? id);
            Changes.Add(new { change = isEnum ? "removeEnum" : "removeRecord", path = id });
        }

        /// <summary>Removes records that a removed field hosted (created for that field), when nothing else uses them.</summary>
        private void RemoveOrphans(HashSet<string> hosted)
        {
            var queue = new Queue<string>(hosted);
            while (queue.Count > 0)
            {
                var id = queue.Dequeue();
                var descriptor = Descriptors.FirstOrDefault(d => string.Equals(Attr(d, "ID."), id, StringComparison.OrdinalIgnoreCase));
                if (descriptor is null || Attr(descriptor, "IsRoot") == "1" || UsersOf(id).Any(u => !u.Descriptor.Equals(descriptor)))
                {
                    continue;
                }

                foreach (var item in Items(descriptor).Where(i => Attr(i, "IsTypeDescriptorHost") == "1"))
                {
                    if (Attr(item, "TypeDescriptor") is { } own)
                    {
                        queue.Enqueue(own);
                    }
                }

                var labels = Items(descriptor).Select(i => Attr(i, "Label")).Append(Attr(descriptor, "Label")).ToList();
                descriptor.Remove();
                foreach (var label in labels)
                {
                    DropLabelIfUnused(label);
                }

                Changes.Add(new { change = "removeHostedRecord", path = id });
            }
        }

        private void SetLabel(string path, LabelChange label)
        {
            var at = $"labels '{path}'";
            var parts = path.Split('/');
            if (parts.Length == 1)
            {
                var descriptor = FindAny(parts[0], at);
                SetItemLabel(descriptor, Attr(descriptor, "ID.")!, label);
                return;
            }

            var (owner, itemName) = SplitPath(path, at);
            var d = FindAny(owner, at);
            var item = Items(d).FirstOrDefault(i => string.Equals(Attr(i, "Name"), itemName, StringComparison.OrdinalIgnoreCase))
                ?? throw new ScaffoldException("MODIFY_NOT_FOUND", $"{at}: '{Attr(d, "ID.")}' has no field or value '{itemName}'.");
            SetItemLabel(item, $"{Attr(d, "ID.")}/{Attr(item, "Name")}", label);
        }

        private void SetItemLabel(XElement element, string path, LabelChange label)
        {
            var old = Attr(element, "Label");
            var parts = path.Split('/');
            var value = LabelRef(label, parts.Length == 1 ? LabelId(parts[0], "Label") : LabelId(parts[0], parts[1]));
            if (value == old)
            {
                return;
            }

            SetSorted(element, "Label", value);
            if (Attr(element, "Description") is { } description && description == old)
            {
                SetSorted(element, "Description", value);
            }

            DropLabelIfUnused(old);
            Changes.Add(new { change = "setLabel", path, label = value });
        }

        /// <summary>The label value to write: an application label as it is, or a new ER label.</summary>
        private string LabelRef(LabelChange label, string baseId)
        {
            var text = label.Text?.Trim();
            if (text is not null && AppLabel().IsMatch(text))
            {
                return text;
            }

            var texts = label.Texts ?? new Dictionary<string, string> { [language] = label.Text! };
            var list = LabelList();
            var ids = list.Elements("ERLabel").Select(l => Attr(l, "LabelId")).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var id = baseId;
            for (var n = 2; ids.Contains(id); n++)
            {
                id = $"{baseId}_{n}";
            }

            foreach (var (lang, value) in texts.OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(El("ERLabel", ("LabelId", id), ("LabelValue", value), ("LanguageId", lang)));
            }

            var languages = FileLanguages();
            var missing = languages.Where(l => !texts.ContainsKey(l)).OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList();
            if (missing.Count > 0)
            {
                var shown = string.Join(", ", missing.Take(10)) + (missing.Count > 10 ? $" and {missing.Count - 10} more" : "");
                Warnings.Add($"The label '{id}' has no text in {shown}: languages that the configuration's other labels have.");
            }

            LabelsAdded.Add(new { id, languages = texts.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList() });
            return "@GER_LABEL:" + id;
        }

        private HashSet<string>? _fileLanguages;

        private HashSet<string> FileLanguages() => _fileLanguages ??=
            (solution.Element("Labels")?.Descendants("ERLabel").Select(l => Attr(l, "LanguageId") ?? "") ?? [])
                .Where(l => l.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

        /// <summary>The ERSolution's label list; made (before Vendor) when the configuration has no labels.</summary>
        private XElement LabelList()
        {
            FileLanguages();
            var labels = solution.Element("Labels");
            if (labels is null)
            {
                labels = new XElement("Labels", new XElement("ERClassList", new XElement("Contents.")));
                var vendor = solution.Element("Vendor");
                if (vendor is not null)
                {
                    vendor.AddBeforeSelf(labels);
                }
                else
                {
                    solution.AddFirst(labels);
                }
            }

            var classList = labels.Element("ERClassList") ?? new XElement("ERClassList");
            if (classList.Parent is null)
            {
                labels.Add(classList);
            }

            var contents = classList.Element("Contents.");
            if (contents is null)
            {
                contents = new XElement("Contents.");
                classList.Add(contents);
            }

            return contents;
        }

        /// <summary>Removes the ER label of a removed or replaced label reference, when nothing else in the configuration uses it.</summary>
        private void DropLabelIfUnused(string? label)
        {
            const string prefix = "@GER_LABEL:";
            if (label is null || !label.StartsWith(prefix, StringComparison.Ordinal))
            {
                return;
            }

            var root = solution.Document!.Root!;
            // A whole label ID only: @GER_LABEL:Amount is not used by @GER_LABEL:Amount_2.
            var pattern = new System.Text.RegularExpressions.Regex(System.Text.RegularExpressions.Regex.Escape(label) + "(?![A-Za-z0-9_])");
            var used = root.Descendants().Attributes().Any(a => a.Parent!.Name.LocalName != "ERLabel" && pattern.IsMatch(a.Value));
            if (used)
            {
                return;
            }

            var id = label[prefix.Length..];
            var removed = solution.Element("Labels")?.Descendants("ERLabel").Where(l => Attr(l, "LabelId") == id).ToList() ?? [];
            removed.ForEach(l => l.Remove());
        }

        private IEnumerable<(XElement Descriptor, string Path)> UsersOf(string id) =>
            Descriptors.SelectMany(d => Items(d)
                .Where(i => string.Equals(Attr(i, "TypeDescriptor"), id, StringComparison.OrdinalIgnoreCase))
                .Select(i => (d, $"{Attr(d, "ID.")}/{Attr(i, "Name")}")));

        /// <summary>A record or enum by ID, or else by name when only one has it.</summary>
        private XElement? Find(string name, bool isEnum, string at, bool required)
        {
            var kind = isEnum ? "enum" : "record";
            var all = Descriptors;
            var match = all.FirstOrDefault(d => string.Equals(Attr(d, "ID."), name, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                var byName = all.Where(d => string.Equals(Attr(d, "Name"), name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (byName.Count > 1)
                {
                    throw new ScaffoldException("AMBIGUOUS",
                        $"{at}: {byName.Count} records or enums are named '{name}'. Give the ID: {string.Join(", ", byName.Select(d => Attr(d, "ID.")))}.");
                }

                match = byName.FirstOrDefault();
            }

            if (match is not null && (Attr(match, "IsEnum") == "1") != isEnum)
            {
                throw new ScaffoldException("MODIFY_WRONG_KIND", $"{at}: '{name}' is {(isEnum ? "a record" : "an enum")}, not {(isEnum ? "an enum" : "a record")}.");
            }

            return match is null && required
                ? throw new ScaffoldException("MODIFY_NOT_FOUND", $"{at}: the model has no {kind} '{name}'.")
                : match;
        }

        private XElement FindAny(string name, string at) =>
            Descriptors.FirstOrDefault(d => string.Equals(Attr(d, "ID."), name, StringComparison.OrdinalIgnoreCase))
            ?? Find(name, isEnum: false, at, required: false)
            ?? Find(name, isEnum: true, at, required: true)!;

        private static (string Owner, string Item) SplitPath(string path, string at)
        {
            var parts = path.Split('/');
            return parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0
                ? (parts[0], parts[1])
                : throw new ScaffoldException("INVALID_SPEC", $"{at}: '{path}' must be '<record or enum>/<field or value>'.");
        }

        private static IEnumerable<XElement> Items(XElement descriptor) =>
            descriptor.Element("Contents.")?.Elements("ERDataContainerDescriptorItem") ?? [];

        private static XElement Contents(XElement e)
        {
            var contents = e.Element("Contents.");
            if (contents is null)
            {
                contents = new XElement("Contents.");
                e.Add(contents);
            }

            return contents;
        }

        /// <summary>Adds a field in name order when the record's fields are in name order (as ER writes them); else last.</summary>
        private static void Insert(XElement record, XElement item)
        {
            var contents = Contents(record);
            var items = contents.Elements("ERDataContainerDescriptorItem").ToList();
            var names = items.Select(i => Attr(i, "Name") ?? "").ToList();
            var sorted = names.Zip(names.Skip(1)).All(p => string.Compare(p.First, p.Second, StringComparison.OrdinalIgnoreCase) <= 0);
            var after = sorted
                ? items.LastOrDefault(i => string.Compare(Attr(i, "Name"), Attr(item, "Name"), StringComparison.OrdinalIgnoreCase) < 0)
                : null;
            if (!sorted || items.Count == 0)
            {
                contents.Add(item);
            }
            else if (after is null)
            {
                items[0].AddBeforeSelf(item);
            }
            else
            {
                after.AddAfterSelf(item);
            }
        }
    }
}
