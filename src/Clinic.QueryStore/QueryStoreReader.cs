using Microsoft.Data.SqlClient;

namespace SqlClinic.QueryStore;

/// <summary>
/// Reads Query Store in the database the connection string names. Read-only, apart from <see cref="FlushAsync"/>,
/// which asks SQL Server to write what it holds in memory to disk. Queries about Query Store itself are left out.
/// </summary>
public sealed class QueryStoreReader(string connectionString)
{
    /// <summary>The queries that cost the most, most first.</summary>
    /// <param name="rankBy">Total duration, CPU or logical reads.</param>
    /// <param name="top">How many queries to return.</param>
    /// <param name="since">Only runtime intervals that ended after this time; all of them when null.</param>
    /// <param name="textContains">Only queries whose text contains this, when given.</param>
    public async Task<IReadOnlyList<QueryStoreQuery>> TopQueriesAsync(
        QueryStoreRanking rankBy = QueryStoreRanking.TotalDuration, int top = 20, DateTimeOffset? since = null,
        string? textContains = null, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(top, 1);
        var orderBy = rankBy switch
        {
            QueryStoreRanking.TotalDuration => "total_duration_us",
            QueryStoreRanking.TotalCpu => "total_cpu_us",
            QueryStoreRanking.TotalLogicalReads => "total_logical_reads",
            _ => throw new ArgumentOutOfRangeException(nameof(rankBy)),
        };

        // Each runtime_stats row is one plan in one interval: average times count is that row's total.
        var sql = $"""
            SELECT TOP (@top)
                q.query_id,
                qt.query_sql_text,
                SUM(rs.count_executions) AS executions,
                SUM(rs.avg_duration * rs.count_executions) AS total_duration_us,
                SUM(rs.avg_cpu_time * rs.count_executions) AS total_cpu_us,
                SUM(rs.avg_logical_io_reads * rs.count_executions) AS total_logical_reads,
                COUNT(DISTINCT p.plan_id) AS plans,
                MAX(rs.last_execution_time) AS last_execution
            FROM sys.query_store_query AS q
            JOIN sys.query_store_query_text AS qt ON qt.query_text_id = q.query_text_id
            JOIN sys.query_store_plan AS p ON p.query_id = q.query_id
            JOIN sys.query_store_runtime_stats AS rs ON rs.plan_id = p.plan_id
            JOIN sys.query_store_runtime_stats_interval AS i ON i.runtime_stats_interval_id = rs.runtime_stats_interval_id
            WHERE q.is_internal_query = 0
              AND qt.query_sql_text NOT LIKE N'%query[_]store%'
              AND (@since IS NULL OR i.end_time > @since)
              AND (@text IS NULL OR qt.query_sql_text LIKE N'%' + @text + N'%')
            GROUP BY q.query_id, qt.query_sql_text
            ORDER BY {orderBy} DESC, q.query_id
            """;

        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@top", top);
        command.Parameters.Add(new SqlParameter("@since", System.Data.SqlDbType.DateTimeOffset) { Value = (object?)since ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter("@text", System.Data.SqlDbType.NVarChar, 4000) { Value = (object?)EscapeLike(textContains) ?? DBNull.Value });

        var queries = new List<QueryStoreQuery>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            queries.Add(new QueryStoreQuery(
                QueryId: reader.GetInt64(0),
                Text: reader.GetString(1),
                Executions: reader.GetInt64(2),
                TotalDurationMs: reader.GetDouble(3) / 1000,
                TotalCpuMs: reader.GetDouble(4) / 1000,
                TotalLogicalReads: reader.GetDouble(5),
                Plans: reader.GetInt32(6),
                LastExecution: reader.GetDateTimeOffset(7)));
        }

        return queries;
    }

    /// <summary>Every plan Query Store has for a query, oldest first, with its averages and its XML.</summary>
    public async Task<IReadOnlyList<QueryStorePlan>> PlansAsync(long queryId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT
                p.plan_id,
                p.query_id,
                SUM(rs.count_executions) AS executions,
                SUM(rs.avg_duration * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) AS avg_duration_us,
                SUM(rs.avg_cpu_time * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) AS avg_cpu_us,
                SUM(rs.avg_logical_io_reads * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) AS avg_reads,
                MAX(rs.max_duration) AS max_duration_us,
                MIN(rs.first_execution_time) AS first_execution,
                MAX(rs.last_execution_time) AS last_execution,
                p.is_forced_plan,
                p.query_plan,
                MIN(rs.min_logical_io_reads) AS min_reads,
                MAX(rs.max_logical_io_reads) AS max_reads,
                SUM(rs.avg_rowcount * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) AS avg_rows,
                MIN(rs.min_rowcount) AS min_rows,
                MAX(rs.max_rowcount) AS max_rows
            FROM sys.query_store_plan AS p
            JOIN sys.query_store_runtime_stats AS rs ON rs.plan_id = p.plan_id
            WHERE p.query_id = @queryId
            GROUP BY p.plan_id, p.query_id, p.is_forced_plan, p.query_plan
            ORDER BY MIN(rs.first_execution_time), p.plan_id
            """;

        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@queryId", queryId);

        var plans = new List<QueryStorePlan>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            plans.Add(new QueryStorePlan(
                PlanId: reader.GetInt64(0),
                QueryId: reader.GetInt64(1),
                Executions: reader.GetInt64(2),
                AverageDurationMs: (reader.IsDBNull(3) ? 0 : reader.GetDouble(3)) / 1000,
                AverageCpuMs: (reader.IsDBNull(4) ? 0 : reader.GetDouble(4)) / 1000,
                AverageLogicalReads: reader.IsDBNull(5) ? 0 : reader.GetDouble(5),
                MaxDurationMs: reader.GetInt64(6) / 1000.0,
                FirstExecution: reader.GetDateTimeOffset(7),
                LastExecution: reader.GetDateTimeOffset(8),
                IsForced: reader.GetBoolean(9),
                PlanXml: reader.IsDBNull(10) ? "" : reader.GetString(10))
            {
                MinLogicalReads = reader.GetInt64(11),
                MaxLogicalReads = reader.GetInt64(12),
                AverageRows = reader.IsDBNull(13) ? 0 : reader.GetDouble(13),
                MinRows = reader.GetInt64(14),
                MaxRows = reader.GetInt64(15),
            });
        }

        return plans;
    }

    /// <summary>Writes Query Store's in-memory data to disk, so a read straight after a workload sees all of it.</summary>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new SqlCommand("EXEC sys.sp_query_store_flush_db", connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static string? EscapeLike(string? text) =>
        text?.Replace("[", "[[]", StringComparison.Ordinal).Replace("%", "[%]", StringComparison.Ordinal).Replace("_", "[_]", StringComparison.Ordinal);
}
