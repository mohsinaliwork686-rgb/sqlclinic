using System.Xml.Linq;

using Microsoft.Data.SqlClient;

namespace SqlClinic.SqlServerTests;

/// <summary>A cached plan for one statement, with its counters from <c>sys.dm_exec_query_stats</c>.</summary>
public sealed record CachedPlan(string Text, long Executions, long LastLogicalReads, string PlanXml)
{
    public IReadOnlyList<PlanOperator> Operators => PlanOperator.Read(PlanXml);
}

/// <summary>One operator in a plan that touches a table or an index: what it did, and to which index.</summary>
public sealed record PlanOperator(string Operation, string Table, string Index)
{
    private static readonly XNamespace Showplan = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";

    /// <summary>
    /// The plan's index operators. A key lookup is written as a clustered index seek with <c>Lookup="1"</c> in the
    /// XML; it's named "Key Lookup" here, as SQL Server's tools show it.
    /// </summary>
    public static IReadOnlyList<PlanOperator> Read(string planXml)
    {
        var plan = XDocument.Parse(planXml);
        return plan.Descendants(Showplan + "RelOp")
            .Select(relOp => (relOp, scan: relOp.Elements(Showplan + "IndexScan").FirstOrDefault()))
            .Where(x => x.scan is not null)
            .Select(x =>
            {
                var target = x.scan!.Element(Showplan + "Object");
                var lookup = (string?)x.scan.Attribute("Lookup") is "1" or "true";
                return new PlanOperator(
                    lookup ? "Key Lookup" : (string)x.relOp.Attribute("PhysicalOp")!,
                    Unquote((string?)target?.Attribute("Table")),
                    Unquote((string?)target?.Attribute("Index")));
            })
            .ToList();
    }

    private static string Unquote(string? name) => name?.Trim('[', ']') ?? "";
}

public static class PlanCacheQueries
{
    /// <summary>Cached plans for statements whose text contains every fragment, most recently run first.</summary>
    public static async Task<IReadOnlyList<CachedPlan>> FindAsync(this SqlServerFixture sql, params string[] fragments)
    {
        await using var connection = await sql.OpenAsync();
        await using var command = new SqlCommand(
            """
            SELECT SUBSTRING(st.text, qs.statement_start_offset / 2 + 1,
                       (CASE qs.statement_end_offset WHEN -1 THEN DATALENGTH(st.text) ELSE qs.statement_end_offset END
                        - qs.statement_start_offset) / 2 + 1),
                   qs.execution_count, qs.last_logical_reads, qp.query_plan
            FROM sys.dm_exec_query_stats AS qs
            CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
            CROSS APPLY sys.dm_exec_text_query_plan(qs.plan_handle, qs.statement_start_offset, qs.statement_end_offset) AS qp
            CROSS APPLY (SELECT CONVERT(int, value) AS dbid FROM sys.dm_exec_plan_attributes(qs.plan_handle)
                         WHERE attribute = 'dbid') AS pa
            -- dm_exec_sql_text has no database for prepared statements, which is everything EF Core sends.
            WHERE pa.dbid = DB_ID() AND st.text NOT LIKE '%dm_exec_query_stats%'
            ORDER BY qs.last_execution_time DESC
            """,
            connection);

        var plans = new List<CachedPlan>();
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            var text = reader.GetString(0);
            if (fragments.All(f => text.Contains(f, StringComparison.OrdinalIgnoreCase)) && !reader.IsDBNull(3))
            {
                plans.Add(new CachedPlan(text, reader.GetInt64(1), reader.GetInt64(2), reader.GetString(3)));
            }
        }

        return plans;
    }
}
