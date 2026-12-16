using Microsoft.Data.SqlClient;

namespace SqlClinic.Report;

/// <summary>An index's key columns in order, and the columns it includes.</summary>
public sealed record IndexInfo(string Name, bool IsClustered, bool IsUnique, IReadOnlyList<string> Keys, IReadOnlyList<string> Included)
{
    public override string ToString() =>
        Included.Count == 0
            ? $"{Name} ({string.Join(", ", Keys)})"
            : $"{Name} ({string.Join(", ", Keys)}) INCLUDE ({string.Join(", ", Included)})";
}

/// <summary>A column and its type. Large-value types (<c>(max)</c>, <c>text</c>, <c>xml</c>) are marked.</summary>
public sealed record ColumnInfo(string Name, string Type, bool IsLarge);

/// <summary>A user table: how many rows it has, its columns, and its indexes.</summary>
public sealed record TableInfo(TableName Name, long Rows, IReadOnlyList<ColumnInfo> Columns, IReadOnlyList<IndexInfo> Indexes)
{
    /// <summary>An index whose first key column is this one: the only kind that can seek on it alone.</summary>
    public IndexInfo? IndexStartingWith(string column) =>
        Indexes.FirstOrDefault(i => i.Keys.Count > 0 && string.Equals(i.Keys[0], column, StringComparison.OrdinalIgnoreCase));

    public ColumnInfo? Column(string name) =>
        Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The user tables in a database, which the report needs alongside the plans: a plan says which index was scanned,
/// not which other indexes exist or which columns are large.
/// </summary>
public sealed class DatabaseSchema(IEnumerable<TableInfo> tables)
{
    private readonly Dictionary<string, TableInfo> _tables =
        tables.ToDictionary(t => t.Name.ToString(), StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<TableInfo> Tables => _tables.Values;

    public TableInfo? Find(TableName name) => _tables.GetValueOrDefault(name.ToString());

    /// <summary>Reads every user table in the database the connection string names.</summary>
    public static async Task<DatabaseSchema> ReadAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT s.name, t.name, SUM(p.rows)
            FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            JOIN sys.partitions AS p ON p.object_id = t.object_id AND p.index_id IN (0, 1)
            WHERE t.is_ms_shipped = 0
            GROUP BY s.name, t.name;

            SELECT s.name, t.name, c.name, TYPE_NAME(c.user_type_id), c.max_length
            FROM sys.columns AS c
            JOIN sys.tables AS t ON t.object_id = c.object_id
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            WHERE t.is_ms_shipped = 0
            ORDER BY s.name, t.name, c.column_id;

            SELECT s.name, t.name, i.name, i.type, i.is_unique, c.name, ic.is_included_column
            FROM sys.indexes AS i
            JOIN sys.tables AS t ON t.object_id = i.object_id
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE t.is_ms_shipped = 0 AND i.type IN (1, 2) AND i.is_disabled = 0 AND i.is_hypothetical = 0
            ORDER BY s.name, t.name, i.index_id, ic.is_included_column, ic.key_ordinal, ic.index_column_id;
            """;

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var rows = new Dictionary<TableName, long>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows[new TableName(reader.GetString(0), reader.GetString(1))] = reader.GetInt64(2);
        }

        await reader.NextResultAsync(cancellationToken);
        var columns = new Dictionary<TableName, List<ColumnInfo>>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var table = new TableName(reader.GetString(0), reader.GetString(1));
            var type = reader.GetString(3);
            var large = reader.GetInt16(4) == -1 || type is "text" or "ntext" or "image" or "xml";
            var shown = reader.GetInt16(4) == -1 && type is "varchar" or "nvarchar" or "varbinary" ? $"{type}(max)" : type;
            columns.TryAdd(table, []);
            columns[table].Add(new ColumnInfo(reader.GetString(2), shown, large));
        }

        await reader.NextResultAsync(cancellationToken);
        var indexes = new Dictionary<TableName, List<(string Name, bool Clustered, bool Unique, List<string> Keys, List<string> Included)>>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var table = new TableName(reader.GetString(0), reader.GetString(1));
            var name = reader.GetString(2);
            indexes.TryAdd(table, []);
            var list = indexes[table];
            if (list.Count == 0 || list[^1].Name != name)
            {
                list.Add((name, reader.GetByte(3) == 1, reader.GetBoolean(4), [], []));
            }

            (reader.GetBoolean(6) ? list[^1].Included : list[^1].Keys).Add(reader.GetString(5));
        }

        return new DatabaseSchema(rows.Select(r => new TableInfo(
            r.Key,
            r.Value,
            columns.GetValueOrDefault(r.Key) ?? [],
            [.. (indexes.GetValueOrDefault(r.Key) ?? []).Select(i => new IndexInfo(i.Name, i.Clustered, i.Unique, i.Keys, i.Included))])));
    }
}
