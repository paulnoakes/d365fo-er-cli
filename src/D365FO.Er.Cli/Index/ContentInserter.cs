using D365FO.Er.Cli.Configurations;
using Microsoft.Data.Sqlite;

namespace D365FO.Er.Cli.Index;

/// <summary>
/// Writes the content of components (fields, elements, data sources, bindings, functions)
/// with prepared commands: the Microsoft package gives about a million rows.
/// </summary>
internal sealed class ContentInserter : IDisposable
{
    private readonly SqliteCommand _field;
    private readonly SqliteCommand _element;
    private readonly SqliteCommand _source;
    private readonly SqliteCommand _binding;
    private readonly SqliteCommand _function;

    // Element rows get their id here, so a child can name its parent row.
    private long _nextElementId;

    public ContentInserter(ConfigurationIndex index)
    {
        _field = index.Prepare(
            "INSERT INTO model_fields(component_row, record, name, type, type_descriptor, record_is_root) VALUES ($c, $1, $2, $3, $4, $5)", 5);
        _element = index.Prepare(
            "INSERT INTO format_elements(id, component_row, parent, kind, name, detail) VALUES ($1, $c, $2, $3, $4, $5)", 5);
        _nextElementId = Convert.ToInt64(index.Scalar("SELECT coalesce(max(id), 0) + 1 FROM format_elements"));
        _source = index.Prepare(
            "INSERT INTO data_sources(component_row, path, kind, target, expression) VALUES ($c, $1, $2, $3, $4)", 4);
        _binding = index.Prepare(
            "INSERT INTO bindings(component_row, kind, target, target_id, property, expression) VALUES ($c, $1, $2, $3, $4, $5)", 5);
        _function = index.Prepare(
            "INSERT INTO functions(component_row, name, uses) VALUES ($c, $1, $2)", 2);
    }

    public void Insert(long componentRow, ComponentContent content)
    {
        foreach (var f in content.Fields)
        {
            Run(_field, componentRow, f.Record, f.Name, f.Type, f.TypeDescriptor, f.RecordIsRoot ? 1 : 0);
        }

        var first = _nextElementId;
        foreach (var e in content.Elements)
        {
            Run(_element, componentRow, _nextElementId++, e.Parent is null ? null : first + e.Parent.Value, e.Kind, e.Name, e.Detail);
        }

        foreach (var d in content.DataSources)
        {
            Run(_source, componentRow, d.Path, d.Kind, d.Target, d.Expression);
        }

        foreach (var b in content.Bindings)
        {
            Run(_binding, componentRow, b.Kind, b.Target, b.TargetId, b.Property, b.Expression);
        }

        var functions = content.Bindings.Select(b => b.Expression)
            .Concat(content.DataSources.Select(d => d.Expression))
            .SelectMany(ContentReader.Functions)
            .GroupBy(f => f);
        foreach (var f in functions)
        {
            Run(_function, componentRow, f.Key, f.Count());
        }
    }

    private static void Run(SqliteCommand command, long componentRow, params object?[] values)
    {
        command.Parameters[0].Value = componentRow;
        for (var i = 0; i < values.Length; i++)
        {
            command.Parameters[i + 1].Value = values[i] ?? DBNull.Value;
        }

        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        _field.Dispose();
        _element.Dispose();
        _source.Dispose();
        _binding.Dispose();
        _function.Dispose();
    }
}
