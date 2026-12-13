namespace D365FO.Er.Cli.Index;

/// <summary>
/// 'find': search the content of the newest version of each configuration in the index
/// (model fields, format elements, data sources, formulas and formula functions).
/// </summary>
public sealed partial class ConfigurationIndex
{
    public static readonly string[] FindTargets = ["field", "element", "datasource", "formula", "function"];

    // The configuration and component of a content row (alias x, with x.component_row).
    private const string OwnerJoin = """
        JOIN components k ON k.id = x.component_row
        JOIN configurations c ON c.file_id = k.file_id
        JOIN files f ON f.id = k.file_id
        """;

    private const string OwnerColumns = "c.solution_id, c.name, c.version, k.kind, k.name, f.path";

    private static object Owner(Microsoft.Data.Sqlite.SqliteDataReader r, int at) => new
    {
        id = r.GetString(at),
        name = r.GetString(at + 1),
        version = r.IsDBNull(at + 2) ? (int?)null : r.GetInt32(at + 2),
        component = r.GetString(at + 3),
        componentName = r.IsDBNull(at + 4) ? null : r.GetString(at + 4),
        file = r.GetString(at + 5),
    };

    /// <param name="what">field, element, datasource, formula or function.</param>
    /// <param name="text">What to look for; a part of a name or formula. For function, the function name.</param>
    /// <param name="kind">Element kind (XMLElement, ExcelCell, ...) or data source kind (Table, Class, ...).</param>
    /// <param name="inConfiguration">Search only this configuration (ID or name).</param>
    public object Find(string what, string? text, string? kind, string? inConfiguration, int limit)
    {
        var where = new List<string>();
        var parameters = new List<(string, object?)>();

        if (!string.IsNullOrWhiteSpace(inConfiguration))
        {
            var ids = ResolveSolutionIds(inConfiguration);
            where.Add($"c.solution_id IN ({string.Join(',', ids.Select((_, i) => "$in" + i))})");
            parameters.AddRange(ids.Select((id, i) => ("$in" + i, (object?)id)));
        }

        if (!string.IsNullOrWhiteSpace(kind))
        {
            where.Add("x.kind = $kind COLLATE NOCASE");
            parameters.Add(("$kind", kind.Trim()));
        }

        var like = $"%{text?.Trim()}%";
        parameters.Add(("$text", like));

        return what switch
        {
            "field" => FindFields(text, where, parameters, limit),
            "element" => FindElements(where, parameters, limit),
            "datasource" => FindRows(where, parameters, limit,
                "data_sources", "(x.path LIKE $text OR x.target LIKE $text)", "x.path",
                "x.path, x.kind, x.target, x.expression",
                r => new
                {
                    path = r.GetString(0),
                    kind = r.GetString(1),
                    target = r.IsDBNull(2) ? null : r.GetString(2),
                    expression = r.IsDBNull(3) ? null : r.GetString(3),
                }),
            "formula" => FindFormulas(where, parameters, limit),
            "function" => FindFunctions(text, where.Select(w => w.Replace("x.kind", "k.kind")).ToList(), parameters, limit),
            _ => throw new IndexQueryException("INVALID_ARGUMENT",
                $"Unknown target '{what}'. Use one of: {string.Join(", ", FindTargets)}."),
        };
    }

    private object FindFields(string? text, List<string> where, List<(string, object?)> parameters, int limit)
    {
        // "Record/Field" searches both parts.
        var slash = text?.IndexOf('/') ?? -1;
        string condition;
        if (slash >= 0)
        {
            condition = "x.record LIKE $record AND x.name LIKE $field";
            parameters.Add(("$record", $"%{text![..slash].Trim()}%"));
            parameters.Add(("$field", $"%{text[(slash + 1)..].Trim()}%"));
        }
        else
        {
            condition = "x.name LIKE $text";
        }

        // Kind filters the field type here (String, Record list, EnumValue, ...).
        var typeWhere = where.Select(w => w.Replace("x.kind", "x.type")).ToList();
        return FindRows(typeWhere, parameters, limit, "model_fields", condition, "x.record, x.name",
            "x.record, x.name, x.type, x.type_descriptor, x.record_is_root",
            r => new
            {
                record = r.GetString(0),
                field = r.GetString(1),
                type = r.IsDBNull(2) ? null : r.GetString(2),
                typeDescriptor = r.IsDBNull(3) ? null : r.GetString(3),
                recordIsRoot = r.GetInt32(4) == 1,
            });
    }

    private object FindElements(List<string> where, List<(string, object?)> parameters, int limit)
    {
        var result = FindMatches(where, parameters, limit, "format_elements", "x.name LIKE $text", "x.name",
            "x.id, x.kind, x.name, x.detail",
            r => (Id: r.GetInt64(0), Kind: r.GetString(1), Name: r.GetString(2), Detail: r.IsDBNull(3) ? null : r.GetString(3)));

        var paths = ElementPaths(result.Items.Select(i => i.Match.Id).ToList());
        return new
        {
            result.Total,
            result.Returned,
            items = result.Items.Select(i => new
            {
                configuration = i.Owner,
                element = new { kind = i.Match.Kind, name = i.Match.Name, path = paths.GetValueOrDefault(i.Match.Id), detail = i.Match.Detail },
            }),
        };
    }

    private object FindFormulas(List<string> where, List<(string, object?)> parameters, int limit)
    {
        // Bindings and calculated data sources together.
        var filter = where.Count > 0 ? " AND " + string.Join(" AND ", where) : "";
        var union = $"""
            SELECT 'binding' AS source, x.component_row, x.kind, x.target, x.property, x.expression FROM bindings x
            UNION ALL
            SELECT 'datasource', x.component_row, x.kind, x.path, NULL, x.expression FROM data_sources x WHERE x.expression IS NOT NULL
            """;
        string Sql(string columns) => $"""
            WITH u AS ({union})
            SELECT {columns} FROM u x {OwnerJoin}
            WHERE x.expression LIKE $text{filter}
            """;

        var total = Convert.ToInt32(Scalar(Sql("count(*)"), [.. parameters]));
        var items = Query(Sql($"x.source, x.kind, x.target, x.property, x.expression, {OwnerColumns}") +
            $" ORDER BY c.name COLLATE NOCASE, length(x.expression) LIMIT {limit}",
            r => new
            {
                configuration = Owner(r, 5),
                formula = new
                {
                    source = r.GetString(0),
                    kind = r.GetString(1),
                    target = r.IsDBNull(2) ? null : r.GetString(2),
                    property = r.IsDBNull(3) ? null : r.GetString(3),
                    expression = r.GetString(4),
                },
            },
            [.. parameters]);

        return new { total, returned = items.Count, items };
    }

    private object FindFunctions(string? text, List<string> where, List<(string, object?)> parameters, int limit)
    {
        var filter = where.Count > 0 ? " AND " + string.Join(" AND ", where) : "";

        // No name: list the functions in use, most used first.
        if (string.IsNullOrWhiteSpace(text))
        {
            var functions = Query($"""
                SELECT x.name, sum(x.uses), count(DISTINCT c.solution_id) FROM functions x {OwnerJoin}
                WHERE 1 = 1{filter} GROUP BY x.name ORDER BY 2 DESC LIMIT {limit}
                """,
                r => new { function = r.GetString(0), uses = r.GetInt32(1), configurations = r.GetInt32(2) },
                [.. parameters]);
            var count = Convert.ToInt32(Scalar($"SELECT count(DISTINCT x.name) FROM functions x {OwnerJoin} WHERE 1 = 1{filter}", [.. parameters]));
            return new { total = count, returned = functions.Count, items = functions };
        }

        var name = text.Trim().ToUpperInvariant();
        parameters.Add(("$name", name));
        parameters.Add(("$call", $"%{name}(%"));
        var total = Convert.ToInt32(Scalar($"SELECT count(DISTINCT k.id) FROM functions x {OwnerJoin} WHERE x.name = $name{filter}", [.. parameters]));
        var rows = Query($"""
            SELECT x.uses, x.component_row, {OwnerColumns} FROM functions x {OwnerJoin}
            WHERE x.name = $name{filter} ORDER BY x.uses DESC, c.name COLLATE NOCASE LIMIT {limit}
            """,
            r => (Uses: r.GetInt32(0), Row: r.GetInt64(1), Owner: Owner(r, 2)),
            [.. parameters]);

        // One short example of each component: the shortest formula that calls the function.
        var items = rows.Select(row => new
        {
            configuration = row.Owner,
            uses = row.Uses,
            example = Scalar("""
                SELECT expression FROM (
                    SELECT expression FROM bindings WHERE component_row = $row AND upper(expression) LIKE $call
                    UNION ALL
                    SELECT expression FROM data_sources WHERE component_row = $row AND upper(expression) LIKE $call)
                ORDER BY length(expression) LIMIT 1
                """, ("$row", row.Row), ("$call", $"%{name}(%")) as string,
        }).ToList();

        return new { function = name, total, returned = items.Count, items };
    }

    private sealed record Found<T>(int Total, int Returned, List<(object Owner, T Match)> Items);

    private Found<T> FindMatches<T>(List<string> where, List<(string, object?)> parameters, int limit,
        string table, string condition, string order, string columns, Func<Microsoft.Data.Sqlite.SqliteDataReader, T> map)
    {
        var filter = string.Join(" AND ", [condition, .. where]);
        var total = Convert.ToInt32(Scalar($"SELECT count(*) FROM {table} x {OwnerJoin} WHERE {filter}", [.. parameters]));
        var columnCount = columns.Split(',').Length;
        var items = Query($"""
            SELECT {columns}, {OwnerColumns} FROM {table} x {OwnerJoin}
            WHERE {filter} ORDER BY c.name COLLATE NOCASE, {order} LIMIT {limit}
            """,
            r => (Owner(r, columnCount), map(r)),
            [.. parameters]);
        return new Found<T>(total, items.Count, items);
    }

    // FindRows for the targets whose items are the content row and its owner.
    private object FindRows(List<string> where, List<(string, object?)> parameters, int limit,
        string table, string condition, string order, string columns, Func<Microsoft.Data.Sqlite.SqliteDataReader, object> map)
    {
        var found = FindMatches<object>(where, parameters, limit, table, condition, order, columns, map);
        var key = table == "model_fields" ? "field" : "dataSource";
        return new
        {
            total = found.Total,
            returned = found.Returned,
            items = found.Items.Select(i => new Dictionary<string, object> { ["configuration"] = i.Owner, [key] = i.Match }),
        };
    }

    /// <summary>Builds "Root/Child/Element" for element rows, from their parent links.</summary>
    private Dictionary<long, string> ElementPaths(List<long> ids)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var rows = Query($"""
            WITH RECURSIVE up(start, id, parent, name, depth) AS (
                SELECT id, id, parent, name, 0 FROM format_elements WHERE id IN ({string.Join(',', ids)})
                UNION ALL
                SELECT up.start, p.id, p.parent, p.name, up.depth + 1 FROM up JOIN format_elements p ON p.id = up.parent
            )
            SELECT start, depth, name FROM up
            """,
            r => (Start: r.GetInt64(0), Depth: r.GetInt32(1), Name: r.GetString(2)));

        return rows.GroupBy(r => r.Start)
            .ToDictionary(g => g.Key, g => string.Join('/', g.OrderByDescending(r => r.Depth).Select(r => r.Name)));
    }
}
