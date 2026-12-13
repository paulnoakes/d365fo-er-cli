using System.Collections.Concurrent;
using System.Diagnostics;
using D365FO.Er.Cli.Configurations;
using Microsoft.Data.Sqlite;

namespace D365FO.Er.Cli.Index;

/// <summary>A problem with one file during a scan.</summary>
public sealed record ScanProblem(string File, string Code, string Message);

/// <summary>What a scan of one or more folders did.</summary>
public sealed record ScanResult(
    string IndexPath,
    IReadOnlyList<string> Folders,
    int FilesFound,
    int Added,
    int Updated,
    int Unchanged,
    int Removed,
    int Skipped,
    int Errors,
    int ContentRead,
    double DurationSeconds,
    IReadOnlyList<ScanProblem> Problems);

/// <summary>
/// The configuration index: a SQLite catalogue of the exported ER configurations in
/// folders that the user adds. It holds the summary of each file (the same data as
/// 'info'), so commands can find a configuration and resolve its parent, its data model
/// and its base across files.
/// </summary>
public sealed partial class ConfigurationIndex : IDisposable
{
    /// <summary>
    /// Bump when the schema or what the readers take from a file changes: an older index is
    /// then rebuilt when it is opened. 3: ERExcelPictureComponent elements.
    /// </summary>
    private const int SchemaVersion = 3;

    /// <summary>At most this many problems are returned by a scan.</summary>
    private const int MaxProblems = 25;

    /// <summary>Files read in parallel before they are written.</summary>
    private const int ReadBatchSize = 64;

    private readonly SqliteConnection _connection;

    // Microsoft.Data.Sqlite needs every command in an open transaction to name it.
    private SqliteTransaction? _transaction;

    private ConfigurationIndex(string path, SqliteConnection connection)
    {
        Path = path;
        _connection = connection;
    }

    public string Path { get; }

    /// <summary>
    /// The index file: D365FO_ER_INDEX if set, else
    /// %LOCALAPPDATA%\d365fo-er-cli\index.sqlite (~/.local/share on Linux).
    /// </summary>
    public static string DefaultPath()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("D365FO_ER_INDEX");
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return System.IO.Path.GetFullPath(fromEnvironment);
        }

        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return System.IO.Path.Combine(root, "d365fo-er-cli", "index.sqlite");
    }

    /// <summary>Opens the index, and creates it if <paramref name="create"/> is true.</summary>
    /// <returns>Null when the index does not exist and <paramref name="create"/> is false.</returns>
    public static ConfigurationIndex? Open(string path, bool create)
    {
        if (!create && !File.Exists(path))
        {
            return null;
        }

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString());
        connection.Open();

        var index = new ConfigurationIndex(path, connection);
        index.Execute("PRAGMA foreign_keys = ON;");
        if (index.EnsureSchema() && index.Folders().Count > 0)
        {
            // The schema changed and the old content was dropped: read the folders again.
            index.Refresh();
        }

        return index;
    }

    public void Dispose() => _connection.Dispose();

    // ---------------------------------------------------------------- schema

    /// <returns>True when the schema was made again (the index content is empty).</returns>
    private bool EnsureSchema()
    {
        var version = Convert.ToInt32(Scalar("PRAGMA user_version;"));
        if (version == SchemaVersion)
        {
            return false;
        }

        // An index is a cache of the files: when the schema changes, start again.
        // The folder list is kept, so 'index refresh' fills it again.
        var folders = version > 0 && TableExists("folders")
            ? Query("SELECT path, added_utc FROM folders", r => (r.GetString(0), r.GetString(1)))
            : [];

        Execute("""
            DROP TABLE IF EXISTS functions;
            DROP TABLE IF EXISTS bindings;
            DROP TABLE IF EXISTS data_sources;
            DROP TABLE IF EXISTS format_elements;
            DROP TABLE IF EXISTS model_fields;
            DROP TABLE IF EXISTS components;
            DROP TABLE IF EXISTS configurations;
            DROP TABLE IF EXISTS files;
            DROP TABLE IF EXISTS folders;

            CREATE TABLE folders (
                id          INTEGER PRIMARY KEY,
                path        TEXT NOT NULL UNIQUE COLLATE NOCASE,
                added_utc   TEXT NOT NULL,
                scanned_utc TEXT
            );

            CREATE TABLE files (
                id            INTEGER PRIMARY KEY,
                folder_id     INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE,
                path          TEXT NOT NULL UNIQUE COLLATE NOCASE,
                size          INTEGER NOT NULL,
                modified      INTEGER NOT NULL,
                status        TEXT NOT NULL,      -- ok | skipped | error
                content       INTEGER NOT NULL DEFAULT 0,  -- 1: content tables hold this file
                error_code    TEXT,
                error_message TEXT
            );

            CREATE TABLE configurations (
                file_id        INTEGER PRIMARY KEY REFERENCES files(id) ON DELETE CASCADE,
                solution_id    TEXT NOT NULL,
                name           TEXT NOT NULL,
                description    TEXT,
                kind           TEXT NOT NULL,
                version        INTEGER,
                public_version TEXT,
                status         TEXT,
                vendor         TEXT,
                countries      TEXT NOT NULL,     -- comma-separated
                parent_id      TEXT,
                parent_version INTEGER
            );
            CREATE INDEX ix_configurations_solution ON configurations(solution_id, version);
            CREATE INDEX ix_configurations_parent ON configurations(parent_id);
            CREATE INDEX ix_configurations_name ON configurations(name COLLATE NOCASE);

            CREATE TABLE components (
                id                   INTEGER PRIMARY KEY,
                file_id              INTEGER NOT NULL REFERENCES files(id) ON DELETE CASCADE,
                kind                 TEXT NOT NULL,
                component_id         TEXT NOT NULL,
                version              INTEGER,
                name                 TEXT,
                derived_from_id      TEXT,
                derived_from_version INTEGER,
                has_delta            INTEGER NOT NULL,
                roots                TEXT,
                model_id             TEXT,
                model_version        INTEGER,
                model_name           TEXT,
                model_root           TEXT,
                direction            TEXT,
                format_id            TEXT,
                format_version       INTEGER,
                file_types           TEXT,
                import               INTEGER
            );
            CREATE INDEX ix_components_id ON components(component_id, version);
            CREATE INDEX ix_components_file ON components(file_id);

            -- Content of each component (step 5b), for the newest version of each
            -- configuration only. Searched with LIKE, so few indexes.
            CREATE TABLE model_fields (
                component_row   INTEGER NOT NULL REFERENCES components(id) ON DELETE CASCADE,
                record          TEXT NOT NULL,
                name            TEXT NOT NULL,
                type            TEXT,
                type_descriptor TEXT,
                record_is_root  INTEGER NOT NULL
            );
            CREATE INDEX ix_model_fields_component ON model_fields(component_row);

            CREATE TABLE format_elements (
                id            INTEGER PRIMARY KEY,
                component_row INTEGER NOT NULL REFERENCES components(id) ON DELETE CASCADE,
                parent        INTEGER,            -- the named parent element; the path is built from it
                kind          TEXT NOT NULL,
                name          TEXT NOT NULL,
                detail        TEXT
            );
            CREATE INDEX ix_format_elements_component ON format_elements(component_row);

            CREATE TABLE data_sources (
                component_row INTEGER NOT NULL REFERENCES components(id) ON DELETE CASCADE,
                path          TEXT NOT NULL,
                kind          TEXT NOT NULL,
                target        TEXT,
                expression    TEXT
            );
            CREATE INDEX ix_data_sources_component ON data_sources(component_row);
            CREATE INDEX ix_data_sources_target ON data_sources(target COLLATE NOCASE);

            CREATE TABLE bindings (
                component_row INTEGER NOT NULL REFERENCES components(id) ON DELETE CASCADE,
                kind          TEXT NOT NULL,       -- Format | Model | Validation
                target        TEXT,
                target_id     TEXT,
                property      TEXT,
                expression    TEXT NOT NULL
            );
            CREATE INDEX ix_bindings_component ON bindings(component_row);

            -- How many times each component calls each formula function.
            CREATE TABLE functions (
                component_row INTEGER NOT NULL REFERENCES components(id) ON DELETE CASCADE,
                name          TEXT NOT NULL,
                uses          INTEGER NOT NULL
            );
            CREATE INDEX ix_functions_name ON functions(name);
            CREATE INDEX ix_functions_component ON functions(component_row);
            """);

        foreach (var (path, added) in folders)
        {
            Execute("INSERT INTO folders(path, added_utc) VALUES ($p, $a)", ("$p", path), ("$a", added));
        }

        Execute($"PRAGMA user_version = {SchemaVersion};");
        return true;
    }

    private bool TableExists(string name) =>
        Convert.ToInt32(Scalar("SELECT count(*) FROM sqlite_master WHERE type='table' AND name=$n", ("$n", name))) > 0;

    // ---------------------------------------------------------------- folders and scans

    public static string NormalizeFolder(string folder) =>
        System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder));

    /// <summary>Adds a folder (if new) and scans it.</summary>
    public ScanResult AddFolder(string folder)
    {
        folder = NormalizeFolder(folder);
        Execute("INSERT OR IGNORE INTO folders(path, added_utc) VALUES ($p, $a)",
            ("$p", folder), ("$a", DateTime.UtcNow.ToString("O")));
        return Scan([folder]);
    }

    /// <summary>Scans every folder in the index again.</summary>
    public ScanResult Refresh() => Scan(Folders().Select(f => f.Path).ToList());

    /// <summary>Removes a folder and everything indexed from it.</summary>
    public bool RemoveFolder(string folder)
    {
        if (Execute("DELETE FROM folders WHERE path = $p", ("$p", NormalizeFolder(folder))) == 0)
        {
            return false;
        }

        // An older version in another folder may now be the newest.
        SyncContent();
        return true;
    }

    public IReadOnlyList<(string Path, string AddedUtc, string? ScannedUtc)> Folders() =>
        Query("SELECT path, added_utc, scanned_utc FROM folders ORDER BY path",
            r => (r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)));

    private ScanResult Scan(IReadOnlyList<string> folders)
    {
        var watch = Stopwatch.StartNew();
        int found = 0, added = 0, updated = 0, unchanged = 0, removed = 0, skipped = 0, errors = 0;
        var problems = new List<ScanProblem>();

        foreach (var folder in folders)
        {
            var folderId = Convert.ToInt64(Scalar("SELECT id FROM folders WHERE path = $p", ("$p", folder)));
            var known = Query("SELECT path, size, modified FROM files WHERE folder_id = $f",
                    r => (Path: r.GetString(0), Size: r.GetInt64(1), Modified: r.GetInt64(2)), ("$f", folderId))
                .ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);

            var files = Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, "*.xml", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    MatchCasing = MatchCasing.CaseInsensitive,
                }).Select(p => new FileInfo(p)).ToList()
                : [];
            found += files.Count;

            var toRead = new List<FileInfo>();
            foreach (var file in files)
            {
                if (known.Remove(file.FullName, out var old))
                {
                    if (old.Size == file.Length && old.Modified == file.LastWriteTimeUtc.Ticks)
                    {
                        unchanged++;
                        continue;
                    }

                    updated++;
                }
                else
                {
                    added++;
                }

                toRead.Add(file);
            }

            using var transaction = _connection.BeginTransaction();
            _transaction = transaction;
            foreach (var gone in known.Keys)
            {
                Execute("DELETE FROM files WHERE path = $p", ("$p", gone));
                removed++;
            }

            // Read a batch in parallel, then write it; one transaction for the folder.
            foreach (var batch in toRead.Chunk(ReadBatchSize))
            {
                var results = new ConcurrentBag<(FileInfo File, ConfigurationInfo? Info, ConfigurationReadException? Error)>();
                Parallel.ForEach(batch, file =>
                {
                    try
                    {
                        results.Add((file, ConfigurationReader.Read(file.FullName), null));
                    }
                    catch (ConfigurationReadException ex)
                    {
                        results.Add((file, null, ex));
                    }
                });

                foreach (var (file, info, error) in results.OrderBy(r => r.File.FullName, StringComparer.OrdinalIgnoreCase))
                {
                    Execute("DELETE FROM files WHERE path = $p", ("$p", file.FullName));
                    var status = error is null ? "ok" : error.Code == "NOT_ER_CONFIGURATION" ? "skipped" : "error";
                    var fileId = Convert.ToInt64(Scalar("""
                        INSERT INTO files(folder_id, path, size, modified, status, error_code, error_message)
                        VALUES ($f, $p, $s, $m, $st, $ec, $em) RETURNING id
                        """,
                        ("$f", folderId), ("$p", file.FullName), ("$s", file.Length), ("$m", file.LastWriteTimeUtc.Ticks),
                        ("$st", status), ("$ec", error?.Code), ("$em", error?.Message)));

                    if (info is not null)
                    {
                        InsertConfiguration(fileId, info);
                    }
                    else
                    {
                        if (status == "skipped") { skipped++; } else { errors++; }
                        if (problems.Count < MaxProblems)
                        {
                            problems.Add(new ScanProblem(file.FullName, error!.Code, error.Message));
                        }
                    }
                }
            }

            Execute("UPDATE folders SET scanned_utc = $t WHERE id = $f", ("$t", DateTime.UtcNow.ToString("O")), ("$f", folderId));
            transaction.Commit();
            _transaction = null;
        }

        var contentRead = SyncContent();
        return new ScanResult(Path, folders, found, added, updated, unchanged, removed, skipped, errors, contentRead,
            Math.Round(watch.Elapsed.TotalSeconds, 1), problems);
    }

    private void InsertConfiguration(long fileId, ConfigurationInfo info)
    {
        var c = info.Configuration;
        Execute("""
            INSERT INTO configurations(file_id, solution_id, name, description, kind, version, public_version,
                status, vendor, countries, parent_id, parent_version)
            VALUES ($file, $id, $name, $desc, $kind, $ver, $pub, $status, $vendor, $countries, $pid, $pver)
            """,
            ("$file", fileId), ("$id", c.Id), ("$name", c.Name), ("$desc", c.Description), ("$kind", c.Kind),
            ("$ver", c.Version), ("$pub", c.PublicVersion), ("$status", c.Status), ("$vendor", c.Vendor),
            ("$countries", string.Join(',', c.CountryRegionCodes)), ("$pid", c.Parent?.Id), ("$pver", c.Parent?.Version));

        foreach (var k in info.Components)
        {
            Execute("""
                INSERT INTO components(file_id, kind, component_id, version, name, derived_from_id, derived_from_version,
                    has_delta, roots, model_id, model_version, model_name, model_root, direction, format_id,
                    format_version, file_types, import)
                VALUES ($file, $kind, $id, $ver, $name, $did, $dver, $delta, $roots, $mid, $mver, $mname, $mroot,
                    $dir, $fid, $fver, $types, $import)
                """,
                ("$file", fileId), ("$kind", k.Kind), ("$id", k.Id), ("$ver", k.Version), ("$name", k.Name),
                ("$did", k.DerivedFrom?.Id), ("$dver", k.DerivedFrom?.Version), ("$delta", k.HasDelta ? 1 : 0),
                ("$roots", k.Roots is null ? null : string.Join(',', k.Roots)),
                ("$mid", k.Model?.Id), ("$mver", k.Model?.Version), ("$mname", k.Model?.Name), ("$mroot", k.Model?.Root),
                ("$dir", k.Direction), ("$fid", k.Format?.Id), ("$fver", k.Format?.Version),
                ("$types", k.FileTypes is null ? null : string.Join(',', k.FileTypes)),
                ("$import", k.Import is null ? null : k.Import.Value ? 1 : 0));
        }
    }

    /// <summary>
    /// Keeps the content tables for the newest version of each configuration only: drops the
    /// content of older versions, and reads the content of newest versions that have none.
    /// </summary>
    /// <returns>The number of files whose content was read.</returns>
    private int SyncContent()
    {
        var latest = $"""
            {LatestSql} SELECT f.id FROM latest JOIN files f ON f.path = latest.file_path WHERE rn = 1
            """;

        using var transaction = _connection.BeginTransaction();
        _transaction = transaction;
        try
        {
            var stale = Query($"SELECT id FROM files WHERE content = 1 AND id NOT IN ({latest})", r => r.GetInt64(0));
            foreach (var fileId in stale)
            {
                foreach (var table in new[] { "model_fields", "format_elements", "data_sources", "bindings", "functions" })
                {
                    Execute($"DELETE FROM {table} WHERE component_row IN (SELECT id FROM components WHERE file_id = $f)", ("$f", fileId));
                }

                Execute("UPDATE files SET content = 0 WHERE id = $f", ("$f", fileId));
            }

            var missing = Query($"SELECT id, path FROM files WHERE content = 0 AND id IN ({latest})",
                r => (Id: r.GetInt64(0), Path: r.GetString(1)));

            using var inserter = new ContentInserter(this);
            foreach (var batch in missing.Chunk(ReadBatchSize))
            {
                // Batches keep the memory low: one large format can have 50,000 bindings.
                var results = new ConcurrentBag<(long Id, List<ComponentContent>? Content)>();
                Parallel.ForEach(batch, file =>
                {
                    try
                    {
                        results.Add((file.Id, ContentReader.Read(file.Path)));
                    }
                    catch (Exception ex) when (ex is System.Xml.XmlException or IOException)
                    {
                        // The summary was read; if the file changed since, the next refresh reads it again.
                        results.Add((file.Id, null));
                    }
                });

                foreach (var (fileId, content) in results.OrderBy(r => r.Id))
                {
                    if (content is null)
                    {
                        continue;
                    }

                    var rows = Query("SELECT id FROM components WHERE file_id = $f ORDER BY id", r => r.GetInt64(0), ("$f", fileId));
                    for (var i = 0; i < rows.Count && i < content.Count; i++)
                    {
                        inserter.Insert(rows[i], content[i]);
                    }

                    Execute("UPDATE files SET content = 1 WHERE id = $f", ("$f", fileId));
                }
            }

            transaction.Commit();
            return missing.Count;
        }
        finally
        {
            _transaction = null;
        }
    }

    // ---------------------------------------------------------------- status

    public object Status()
    {
        var folders = Query("""
            SELECT f.path, f.added_utc, f.scanned_utc,
                   (SELECT count(*) FROM files x WHERE x.folder_id = f.id),
                   (SELECT count(*) FROM files x WHERE x.folder_id = f.id AND x.status = 'ok'),
                   (SELECT count(*) FROM files x WHERE x.folder_id = f.id AND x.status = 'skipped'),
                   (SELECT count(*) FROM files x WHERE x.folder_id = f.id AND x.status = 'error')
            FROM folders f ORDER BY f.path
            """,
            r => new
            {
                path = r.GetString(0),
                addedUtc = r.GetString(1),
                scannedUtc = r.IsDBNull(2) ? null : r.GetString(2),
                files = r.GetInt32(3),
                configurationFiles = r.GetInt32(4),
                skipped = r.GetInt32(5),
                errors = r.GetInt32(6),
                exists = Directory.Exists(r.GetString(0)),
            });

        var byKind = Query("""
            SELECT kind, count(DISTINCT solution_id), count(*) FROM configurations GROUP BY kind ORDER BY kind
            """,
            r => new { kind = r.GetString(0), configurations = r.GetInt32(1), versions = r.GetInt32(2) });

        return new
        {
            indexPath = Path,
            exists = true,
            folders,
            configurations = Convert.ToInt32(Scalar("SELECT count(DISTINCT solution_id) FROM configurations")),
            versions = Convert.ToInt32(Scalar("SELECT count(*) FROM configurations")),
            byKind,
        };
    }

    // ---------------------------------------------------------------- SQL helpers

    internal int Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        return command.ExecuteNonQuery();
    }

    internal object? Scalar(string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        return command.ExecuteScalar();
    }

    internal List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var result = new List<T>();
        while (reader.Read())
        {
            result.Add(map(reader));
        }

        return result;
    }

    /// <summary>A command in the open transaction, with parameters $c and $1..$n, to run many times.</summary>
    internal SqliteCommand Prepare(string sql, int count)
    {
        var command = Command(sql, [("$c", null), .. Enumerable.Range(1, count).Select(i => ("$" + i, (object?)null))]);
        command.Prepare();
        return command;
    }

    private SqliteCommand Command(string sql, (string Name, object? Value)[] parameters)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = _transaction;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }
}
