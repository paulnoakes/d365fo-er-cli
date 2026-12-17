using System.Text.RegularExpressions;

namespace D365FO.Er.Cli.Index;

/// <summary>A query on the index failed. <see cref="Code"/> goes into the envelope.</summary>
public sealed class IndexQueryException(string code, string message, object? data = null) : Exception(message)
{
    public string Code { get; } = code;

    /// <summary>Extra data for the envelope, for example the candidates of an ambiguous name.</summary>
    public object? Details { get; } = data;
}

/// <summary>Search and show: read the index, and resolve references across files.</summary>
public sealed partial class ConfigurationIndex
{
    private const int MaxParentDepth = 10;

    [GeneratedRegex(@"^\{?[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}?$")]
    private static partial Regex GuidPattern();

    /// <summary>"ecb0aed8-..." or "{ECB0AED8-...}" → "{ECB0AED8-...}"; null if not a GUID.</summary>
    public static string? NormalizeId(string value)
    {
        value = value.Trim();
        return GuidPattern().IsMatch(value) ? "{" + value.Trim('{', '}').ToUpperInvariant() + "}" : null;
    }

    // The newest version of each configuration in the index, with the number of versions.
    private const string LatestSql = """
        WITH latest AS (
            SELECT c.*, f.path AS file_path,
                   ROW_NUMBER() OVER (PARTITION BY c.solution_id ORDER BY c.version DESC, f.path) AS rn,
                   COUNT(*) OVER (PARTITION BY c.solution_id) AS version_count
            FROM configurations c JOIN files f ON f.id = c.file_id
        )
        """;

    /// <summary>Finds configurations. Returns the newest version of each one.</summary>
    public object Search(string? text, string? kind, string? country, string? parent, int limit)
    {
        var where = new List<string> { "rn = 1" };
        var parameters = new List<(string, object?)>();

        if (!string.IsNullOrWhiteSpace(text))
        {
            var id = NormalizeId(text);
            if (id is not null)
            {
                where.Add("solution_id = $id");
                parameters.Add(("$id", id));
            }
            else
            {
                where.Add("(name LIKE $text OR description LIKE $text)");
                parameters.Add(("$text", $"%{text}%"));
            }
        }

        if (!string.IsNullOrWhiteSpace(kind))
        {
            where.Add("kind = $kind COLLATE NOCASE");
            parameters.Add(("$kind", kind));
        }

        if (!string.IsNullOrWhiteSpace(country))
        {
            where.Add("(',' || countries || ',') LIKE $country");
            parameters.Add(("$country", $"%,{country.Trim().ToUpperInvariant()},%"));
        }

        if (!string.IsNullOrWhiteSpace(parent))
        {
            var parentIds = ResolveSolutionIds(parent);
            where.Add($"parent_id IN ({string.Join(',', parentIds.Select((_, i) => "$p" + i))})");
            parameters.AddRange(parentIds.Select((p, i) => ("$p" + i, (object?)p)));
        }

        var filter = string.Join(" AND ", where);
        var total = Convert.ToInt32(Scalar($"{LatestSql} SELECT count(*) FROM latest WHERE {filter}", [.. parameters]));
        var items = Query($"""
            {LatestSql}
            SELECT solution_id, name, kind, version, public_version, status, countries, version_count,
                   parent_id, parent_version,
                   (SELECT p.name FROM configurations p WHERE p.solution_id = latest.parent_id LIMIT 1),
                   file_path
            FROM latest WHERE {filter}
            ORDER BY name COLLATE NOCASE, solution_id
            LIMIT {limit}
            """,
            r => new
            {
                id = r.GetString(0),
                name = r.GetString(1),
                kind = r.GetString(2),
                latestVersion = r.IsDBNull(3) ? (int?)null : r.GetInt32(3),
                publicVersion = r.IsDBNull(4) ? null : r.GetString(4),
                status = r.IsDBNull(5) ? null : r.GetString(5),
                countryRegionCodes = Split(r.IsDBNull(6) ? null : r.GetString(6)),
                versionsInIndex = r.GetInt32(7),
                parent = r.IsDBNull(8) ? null : new
                {
                    id = r.GetString(8),
                    version = r.IsDBNull(9) ? (int?)null : r.GetInt32(9),
                    name = r.IsDBNull(10) ? null : r.GetString(10),
                },
                file = r.GetString(11),
            },
            [.. parameters]);

        return new { total, returned = items.Count, items };
    }

    /// <summary>
    /// Shows one configuration: its versions in the index, the parent chain, the
    /// configurations under it, and its components with their references resolved.
    /// </summary>
    /// <param name="query">The configuration GUID, or its name.</param>
    /// <param name="version">A version number; the newest version when null.</param>
    public object Show(string query, int? version)
    {
        var ids = ResolveSolutionIds(query);
        if (ids.Count > 1)
        {
            var candidates = ids.Select(id => new { id, name = NameOf(id) }).ToList();
            throw new IndexQueryException("AMBIGUOUS",
                $"'{query}' matches {ids.Count} configurations. Give the GUID or the exact name.", new { candidates });
        }

        var solutionId = ids[0];
        var versions = Query("""
            SELECT c.version, c.public_version, c.status, f.path, c.file_id
            FROM configurations c JOIN files f ON f.id = c.file_id
            WHERE c.solution_id = $id ORDER BY c.version, f.path
            """,
            r => new
            {
                version = r.IsDBNull(0) ? (int?)null : r.GetInt32(0),
                publicVersion = r.IsDBNull(1) ? null : r.GetString(1),
                status = r.IsDBNull(2) ? null : r.GetString(2),
                file = r.GetString(3),
                fileId = r.GetInt64(4),
            },
            ("$id", solutionId));

        var selected = version is null
            ? versions[^1]
            : versions.LastOrDefault(v => v.version == version)
              ?? throw new IndexQueryException("VERSION_NOT_FOUND",
                  $"Version {version} of '{NameOf(solutionId)}' is not in the index. Versions in the index: " +
                  string.Join(", ", versions.Select(v => v.version)) + ".");

        var configuration = Query("""
            SELECT solution_id, name, description, kind, version, public_version, status, vendor, countries,
                   parent_id, parent_version
            FROM configurations WHERE file_id = $f
            """,
            r => new
            {
                id = r.GetString(0),
                name = r.GetString(1),
                description = r.IsDBNull(2) ? null : r.GetString(2),
                kind = r.GetString(3),
                version = r.IsDBNull(4) ? (int?)null : r.GetInt32(4),
                publicVersion = r.IsDBNull(5) ? null : r.GetString(5),
                status = r.IsDBNull(6) ? null : r.GetString(6),
                vendor = r.IsDBNull(7) ? null : r.GetString(7),
                countryRegionCodes = Split(r.IsDBNull(8) ? null : r.GetString(8)),
                parentId = r.IsDBNull(9) ? null : r.GetString(9),
                parentVersion = r.IsDBNull(10) ? (int?)null : r.GetInt32(10),
                file = selected.file,
            },
            ("$f", selected.fileId)).Single();

        // A component version is often in several versions of its configuration.
        // Prefer the configuration version that the parent chain names.
        var pinned = new Dictionary<string, int?>();
        var parentChain = ParentChain(configuration.parentId, configuration.parentVersion, pinned);

        return new
        {
            configuration,
            versions = versions.Select(v => new { v.version, v.publicVersion, v.status, v.file }),
            parentChain,
            children = Children(solutionId),
            components = Components(selected.fileId, pinned),
        };
    }

    /// <summary>
    /// The mappings and formats (newest version of each configuration) that use a data model:
    /// model mappings that name the model, and the mappings and formats under the model's
    /// configuration in the configuration tree. For each name in <paramref name="names"/>, the
    /// bindings whose target or formula has it as a whole name. A text match: it can find a use
    /// that is another field with the same name.
    /// </summary>
    /// <returns>The number of components that use the model, and those of them that use one of the names.</returns>
    public (int Users, List<object> UsingNames) ModelUsers(string solutionId, string modelId, IReadOnlyCollection<string> names)
    {
        var id = NormalizeId(modelId) ?? modelId;
        var solution = NormalizeId(solutionId) ?? solutionId;
        var users = Query($"""
            {LatestSql},
            tree(solution_id) AS (
                SELECT solution_id FROM latest WHERE rn = 1 AND upper(parent_id) = upper($solution)
                UNION
                SELECT l.solution_id FROM latest l JOIN tree t ON upper(l.parent_id) = upper(t.solution_id) WHERE l.rn = 1
            )
            SELECT l.solution_id, l.name, l.version, l.file_path, c.id, c.kind, c.name, c.model_version
            FROM latest l JOIN components c ON c.file_id = l.file_id
            WHERE l.rn = 1 AND (upper(c.model_id) = upper($id)
                OR (c.kind IN ('ModelMapping', 'FormatMapping') AND l.solution_id IN (SELECT solution_id FROM tree)))
            ORDER BY l.name COLLATE NOCASE, c.id
            """,
            r => new
            {
                Id = r.GetString(0),
                Name = r.GetString(1),
                Version = r.IsDBNull(2) ? (int?)null : r.GetInt32(2),
                File = r.GetString(3),
                Row = r.GetInt64(4),
                Kind = r.GetString(5),
                Component = r.IsDBNull(6) ? null : r.GetString(6),
                ModelVersion = r.IsDBNull(7) ? (int?)null : r.GetInt32(7),
            },
            ("$id", id), ("$solution", solution));

        var result = new List<object>();
        foreach (var u in users)
        {
            var uses = new List<object>();
            foreach (var name in names)
            {
                var pattern = "%" + name.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
                uses.AddRange(Query("""
                    SELECT kind, target, expression FROM bindings
                    WHERE component_row = $row AND (target LIKE $p ESCAPE '\' OR expression LIKE $p ESCAPE '\')
                    LIMIT 20
                    """,
                    r => (Kind: r.GetString(0), Target: r.IsDBNull(1) ? null : r.GetString(1), Formula: r.GetString(2)),
                    ("$row", u.Row), ("$p", pattern))
                    .Where(b => HasName(b.Target, name) || HasName(b.Formula, name))
                    .Select(b => (object)new { name, kind = b.Kind, target = b.Target, formula = b.Formula }));
            }

            if (uses.Count == 0)
            {
                continue;
            }

            result.Add(new
            {
                configuration = new { id = u.Id, name = u.Name, version = u.Version, file = u.File },
                component = new { kind = u.Kind, name = u.Component, modelVersion = u.ModelVersion },
                uses,
            });
        }

        return (users.Count, result);
    }

    /// <summary>True when a path or formula has the name as a whole name (not as part of a longer one).</summary>
    private static bool HasName(string? text, string name) =>
        text is not null && System.Text.RegularExpressions.Regex.IsMatch(text,
            $@"(?<![A-Za-z0-9_]){System.Text.RegularExpressions.Regex.Escape(name)}(?![A-Za-z0-9_])",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The file of a configuration version; of its newest version if that one is not indexed.</summary>
    public string? FileOf(string solutionId, int? version) =>
        Scalar("""
            SELECT f.path FROM configurations c JOIN files f ON f.id = c.file_id
            WHERE c.solution_id = $id
            ORDER BY CASE WHEN c.version = $v THEN 0 ELSE 1 END, c.version DESC LIMIT 1
            """, ("$id", NormalizeId(solutionId) ?? solutionId), ("$v", version)) as string;

    /// <summary>
    /// The file that holds a component version (a data model, a format, ...), and the
    /// version found: the asked version, or else the newest indexed one. Null if none.
    /// </summary>
    public (string File, int? Version, string ConfigurationName)? ComponentFile(string componentId, int? version, string kind)
    {
        var rows = Query("""
            SELECT f.path, k.version, c.name FROM components k
            JOIN files f ON f.id = k.file_id JOIN configurations c ON c.file_id = k.file_id
            WHERE k.component_id = $id AND k.kind = $kind
            ORDER BY CASE WHEN k.version = $v THEN 0 ELSE 1 END, k.version DESC, c.version DESC LIMIT 1
            """,
            r => (r.GetString(0), r.IsDBNull(1) ? (int?)null : r.GetInt32(1), r.GetString(2)),
            ("$id", NormalizeId(componentId) ?? componentId), ("$kind", kind), ("$v", version));
        return rows.Count > 0 ? rows[0] : null;
    }

    /// <summary>
    /// A GUID, an exact name or a unique part of a name → the file of that configuration's
    /// newest indexed version. Throws NOT_FOUND or AMBIGUOUS.
    /// </summary>
    public string ResolveFile(string query)
    {
        var ids = ResolveSolutionIds(query);
        if (ids.Count > 1)
        {
            var candidates = ids.Select(id => new { id, name = NameOf(id) }).ToList();
            throw new IndexQueryException("AMBIGUOUS",
                $"'{query}' matches {ids.Count} configurations. Give the GUID or the exact name.", new { candidates });
        }

        return FileOf(ids[0], null)
            ?? throw new IndexQueryException("NOT_FOUND", $"No file of configuration '{query}' is in the index.");
    }

    /// <summary>The versions of a configuration in the index (empty if it is not indexed).</summary>
    public List<int?> ConfigurationVersions(string solutionId) =>
        Query("SELECT version FROM configurations WHERE solution_id = $id ORDER BY version",
            r => r.IsDBNull(0) ? (int?)null : r.GetInt32(0), ("$id", NormalizeId(solutionId) ?? solutionId));

    /// <summary>A GUID, an exact name, or a unique part of a name → configuration GUIDs.</summary>
    private List<string> ResolveSolutionIds(string query)
    {
        var id = NormalizeId(query);
        if (id is not null)
        {
            if (Convert.ToInt32(Scalar("SELECT count(*) FROM configurations WHERE solution_id = $id", ("$id", id))) == 0)
            {
                throw new IndexQueryException("NOT_FOUND", $"No configuration with ID {id} is in the index.");
            }

            return [id];
        }

        var exact = Query("SELECT DISTINCT solution_id FROM configurations WHERE name = $n COLLATE NOCASE",
            r => r.GetString(0), ("$n", query.Trim()));
        if (exact.Count > 0)
        {
            return exact;
        }

        var partial = Query("SELECT DISTINCT solution_id FROM configurations WHERE name LIKE $n",
            r => r.GetString(0), ("$n", $"%{query.Trim()}%"));
        return partial.Count > 0
            ? partial
            : throw new IndexQueryException("NOT_FOUND",
                $"No configuration named '{query}' is in the index. Try 'd365fo-er search {query}'.");
    }

    private string? NameOf(string solutionId) =>
        Scalar("SELECT name FROM configurations WHERE solution_id = $id ORDER BY version DESC LIMIT 1", ("$id", solutionId)) as string;

    /// <summary>Walks up the parents. "found" is exact, otherVersion or missing.</summary>
    private List<object> ParentChain(string? parentId, int? parentVersion, Dictionary<string, int?> pinned)
    {
        var chain = new List<object>();
        var seen = new HashSet<string>();
        while (parentId is not null && chain.Count < MaxParentDepth && seen.Add(parentId))
        {
            var rows = Query("""
                SELECT c.version, c.name, c.kind, c.parent_id, c.parent_version, f.path
                FROM configurations c JOIN files f ON f.id = c.file_id
                WHERE c.solution_id = $id ORDER BY c.version
                """,
                r => (Version: r.IsDBNull(0) ? (int?)null : r.GetInt32(0), Name: r.GetString(1), Kind: r.GetString(2),
                    ParentId: r.IsDBNull(3) ? null : r.GetString(3), ParentVersion: r.IsDBNull(4) ? (int?)null : r.GetInt32(4),
                    File: r.GetString(5)),
                ("$id", parentId));

            if (rows.Count == 0)
            {
                chain.Add(new { id = parentId, version = parentVersion, found = "missing" });
                break;
            }

            var exact = rows.LastOrDefault(r => r.Version == parentVersion);
            var row = exact.Name is not null ? exact : rows[^1];
            pinned[parentId] = parentVersion;
            chain.Add(new
            {
                id = parentId,
                version = parentVersion,
                name = row.Name,
                kind = row.Kind,
                found = exact.Name is not null ? "exact" : "otherVersion",
                file = row.File,
                versionsInIndex = exact.Name is not null ? null : rows.Select(r => r.Version).ToList(),
            });

            parentId = row.ParentId;
            parentVersion = row.ParentVersion;
        }

        return chain;
    }

    private object Children(string solutionId)
    {
        var children = Query($"""
            {LatestSql}
            SELECT solution_id, name, kind, version FROM latest
            WHERE rn = 1 AND parent_id = $id ORDER BY name COLLATE NOCASE
            """,
            r => new { id = r.GetString(0), name = r.GetString(1), kind = r.GetString(2), latestVersion = r.IsDBNull(3) ? (int?)null : r.GetInt32(3) },
            ("$id", solutionId));

        return new { count = children.Count, items = children.Take(50) };
    }

    private List<object> Components(long fileId, Dictionary<string, int?> pinned)
    {
        var rows = Query("""
            SELECT kind, component_id, version, name, derived_from_id, derived_from_version, has_delta, roots,
                   model_id, model_version, model_name, model_root, direction, format_id, format_version,
                   file_types, import,
                   (SELECT content FROM files WHERE id = components.file_id),
                   (SELECT count(*) FROM model_fields WHERE component_row = components.id),
                   (SELECT count(*) FROM format_elements WHERE component_row = components.id),
                   (SELECT count(*) FROM data_sources WHERE component_row = components.id),
                   (SELECT count(*) FROM bindings WHERE component_row = components.id)
            FROM components WHERE file_id = $f ORDER BY id
            """,
            r => new
            {
                Kind = r.GetString(0),
                Id = r.GetString(1),
                Version = r.IsDBNull(2) ? (int?)null : r.GetInt32(2),
                Name = r.IsDBNull(3) ? null : r.GetString(3),
                DerivedId = r.IsDBNull(4) ? null : r.GetString(4),
                DerivedVersion = r.IsDBNull(5) ? (int?)null : r.GetInt32(5),
                HasDelta = r.GetInt32(6) == 1,
                Roots = r.IsDBNull(7) ? null : r.GetString(7),
                ModelId = r.IsDBNull(8) ? null : r.GetString(8),
                ModelVersion = r.IsDBNull(9) ? (int?)null : r.GetInt32(9),
                ModelName = r.IsDBNull(10) ? null : r.GetString(10),
                ModelRoot = r.IsDBNull(11) ? null : r.GetString(11),
                Direction = r.IsDBNull(12) ? null : r.GetString(12),
                FormatId = r.IsDBNull(13) ? null : r.GetString(13),
                FormatVersion = r.IsDBNull(14) ? (int?)null : r.GetInt32(14),
                FileTypes = r.IsDBNull(15) ? null : r.GetString(15),
                Import = r.IsDBNull(16) ? (bool?)null : r.GetInt32(16) == 1,
                Content = r.GetInt32(17) == 1
                    ? new { fields = r.GetInt32(18), elements = r.GetInt32(19), dataSources = r.GetInt32(20), bindings = r.GetInt32(21) }
                    : null,
            },
            ("$f", fileId));

        return rows.Select(c => (object)new
        {
            kind = c.Kind,
            id = c.Id,
            version = c.Version,
            name = c.Name,
            hasDelta = c.HasDelta,
            roots = c.Roots is null ? null : Split(c.Roots),
            fileTypes = c.FileTypes is null ? null : Split(c.FileTypes),
            import = c.Import,
            direction = c.Direction,
            derivedFrom = c.DerivedId is null ? null : ResolveComponent(c.DerivedId, c.DerivedVersion, c.Kind, pinned),
            model = c.ModelId is null ? null : ResolveComponent(c.ModelId, c.ModelVersion, "DataModel", pinned, c.ModelName, c.ModelRoot),
            format = c.FormatId is null ? null : ResolveComponent(c.FormatId, c.FormatVersion, "Format", pinned),
            // Counts of what 'find' can search; null for older versions, whose content is not indexed.
            content = c.Content,
        }).ToList();
    }

    /// <summary>
    /// Finds a component version in the index and the configuration that holds it.
    /// "found" is exact, otherVersion (only other versions are indexed) or missing.
    /// </summary>
    private object ResolveComponent(string id, int? version, string kind, Dictionary<string, int?> pinned,
        string? modelName = null, string? modelRoot = null)
    {
        var rows = Query("""
            SELECT k.version, c.solution_id, c.name, c.version, f.path
            FROM components k
            JOIN configurations c ON c.file_id = k.file_id
            JOIN files f ON f.id = k.file_id
            WHERE k.component_id = $id AND k.kind = $kind
            ORDER BY k.version, c.version
            """,
            r => (Version: r.IsDBNull(0) ? (int?)null : r.GetInt32(0), ConfigurationId: r.GetString(1),
                ConfigurationName: r.GetString(2), ConfigurationVersion: r.IsDBNull(3) ? (int?)null : r.GetInt32(3),
                File: r.GetString(4)),
            ("$id", id), ("$kind", kind));

        var exact = rows.Where(r => r.Version == version).ToList();
        var match = exact.Count > 0
            ? exact.LastOrDefault(r => pinned.TryGetValue(r.ConfigurationId, out var v) && v == r.ConfigurationVersion) is { ConfigurationId: not null } p
                ? p
                : exact[^1]
            : rows.Count > 0 ? rows[^1] : default;
        return new
        {
            id,
            version,
            name = modelName,
            root = modelRoot,
            found = exact.Count > 0 ? "exact" : rows.Count > 0 ? "otherVersion" : "missing",
            configuration = match.ConfigurationId is null ? null : new
            {
                id = match.ConfigurationId,
                name = match.ConfigurationName,
                version = match.ConfigurationVersion,
                file = match.File,
            },
            versionsInIndex = exact.Count > 0 || rows.Count == 0 ? null : rows.Select(r => r.Version).Distinct().ToList(),
        };
    }

    private static string[] Split(string? value) =>
        (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
