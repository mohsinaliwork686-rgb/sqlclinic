using Microsoft.EntityFrameworkCore;

using OrderApi.Data;
using OrderApi.Problems;

using SqlClinic.QueryStore;

namespace SqlClinic.SqlServerTests;

/// <summary>The Query Store reader against workloads run on a real SQL Server, from an emptied Query Store.</summary>
public sealed class QueryStoreTests(SqlServerFixture sql)
{
    private readonly QueryStoreReader _reader = new(sql.ConnectionString);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_scanning_report_ranks_above_a_primary_key_lookup_by_duration_cpu_and_reads()
    {
        await ClearQueryStoreAsync();
        for (var i = 0; i < 10; i++)
        {
            await using var db = sql.NewDb();
            await MonthlySales.SlowAsync(db, 2024, 1 + i, Cancel);
            await CustomerNameAsync(db, 100 + i);
        }

        await _reader.FlushAsync(Cancel);

        foreach (var ranking in Enum.GetValues<QueryStoreRanking>())
        {
            var top = await _reader.TopQueriesAsync(ranking, top: 10, cancellationToken: Cancel);

            Assert.Contains("DATEPART", top[0].Text, StringComparison.Ordinal);
            var lookup = Assert.Single(top, q => q.Text.Contains("FROM [Customers]", StringComparison.Ordinal));
            Assert.NotSame(top[0], lookup);
        }
    }

    [Fact]
    public async Task Totals_count_every_execution_and_reads_follow_the_work()
    {
        await ClearQueryStoreAsync();
        for (var i = 0; i < 7; i++)
        {
            await using var db = sql.NewDb();
            await MonthlySales.SlowAsync(db, 2025, 1 + i, Cancel);
        }

        for (var i = 0; i < 3; i++)
        {
            await using var db = sql.NewDb();
            await CustomerNameAsync(db, 500 + i);
        }

        await _reader.FlushAsync(Cancel);

        var report = Assert.Single(await _reader.TopQueriesAsync(textContains: "DATEPART(year", cancellationToken: Cancel));
        var lookup = Assert.Single(await _reader.TopQueriesAsync(textContains: "FROM [Customers]", cancellationToken: Cancel));
        Assert.Equal((7, 1), (report.Executions, report.Plans));
        Assert.Equal((3, 1), (lookup.Executions, lookup.Plans));
        Assert.True(report.AverageLogicalReads > lookup.AverageLogicalReads * 10,
            $"The report read {report.AverageLogicalReads:N0} pages a run, the lookup {lookup.AverageLogicalReads:N0}.");
        Assert.True(report.TotalDurationMs >= report.AverageDurationMs * 7 - 0.001);
    }

    [Fact]
    public async Task The_status_query_has_two_plans_when_the_first_value_differs_and_the_lookup_plan_reads_far_more()
    {
        await ClearQueryStoreAsync();
        await sql.ClearPlanCacheAsync();
        await StatusAsync(OrderStatus.OnHold);
        await StatusAsync(OrderStatus.Delivered);
        await sql.ClearPlanCacheAsync();
        await StatusAsync(OrderStatus.Delivered);
        await StatusAsync(OrderStatus.OnHold);
        await _reader.FlushAsync(Cancel);

        var query = Assert.Single(await _reader.TopQueriesAsync(textContains: "[o].[Status] = @", cancellationToken: Cancel));
        var plans = await _reader.PlansAsync(query.QueryId, Cancel);

        Assert.Equal((4, 2), (query.Executions, query.Plans));
        Assert.Equal(2, plans.Count);
        Assert.All(plans, plan => Assert.Equal(2, plan.Executions));
        var (sniffedRare, sniffedCommon) = (plans[0], plans[1]);
        Assert.Contains(PlanOperator.Read(sniffedRare.PlanXml), op => op.Operation == "Key Lookup");
        Assert.DoesNotContain(PlanOperator.Read(sniffedCommon.PlanXml), op => op.Operation == "Key Lookup");
        Assert.True(sniffedRare.AverageLogicalReads > sniffedCommon.AverageLogicalReads * 10,
            $"The lookup plan read {sniffedRare.AverageLogicalReads:N0} pages a run, the scan plan {sniffedCommon.AverageLogicalReads:N0}.");
    }

    [Fact]
    public async Task One_plan_reused_for_both_statuses_reads_a_few_pages_for_one_and_thousands_for_the_other()
    {
        await ClearQueryStoreAsync();
        await sql.ClearPlanCacheAsync();
        await StatusAsync(OrderStatus.OnHold);
        await StatusAsync(OrderStatus.Delivered);
        await _reader.FlushAsync(Cancel);

        var query = Assert.Single(await _reader.TopQueriesAsync(textContains: "[o].[Status] = @", cancellationToken: Cancel));
        var plan = Assert.Single(await _reader.PlansAsync(query.QueryId, Cancel));

        // One row back each time, an aggregate, so the reads range with the value and not with the result.
        Assert.Equal((2L, 1L, 1L), (plan.Executions, plan.MinRows, plan.MaxRows));
        Assert.Equal(1, plan.AverageRows, 3);
        Assert.True(plan.MaxLogicalReads > plan.MinLogicalReads * 100,
            $"The plan read {plan.MinLogicalReads:N0} to {plan.MaxLogicalReads:N0} pages a run.");
        Assert.InRange(plan.AverageLogicalReads, plan.MinLogicalReads, plan.MaxLogicalReads);
    }

    [Fact]
    public async Task Since_leaves_out_older_intervals_and_the_reader_leaves_out_its_own_queries()
    {
        await ClearQueryStoreAsync();
        await using (var db = sql.NewDb())
        {
            await CustomerNameAsync(db, 1);
        }

        await _reader.TopQueriesAsync(cancellationToken: Cancel);
        await _reader.FlushAsync(Cancel);

        var all = await _reader.TopQueriesAsync(cancellationToken: Cancel);
        var later = await _reader.TopQueriesAsync(since: DateTimeOffset.UtcNow.AddHours(1), cancellationToken: Cancel);

        Assert.Contains(all, q => q.Text.Contains("FROM [Customers]", StringComparison.Ordinal));
        Assert.DoesNotContain(all, q => q.Text.Contains("query_store", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(later);
    }

    private Task ClearQueryStoreAsync() => sql.ExecuteAsync("ALTER DATABASE CURRENT SET QUERY_STORE CLEAR");

    private static Task<string> CustomerNameAsync(OrderDb db, int id) =>
        db.Customers.Where(c => c.Id == id).Select(c => c.Name).SingleAsync(Cancel);

    private async Task StatusAsync(OrderStatus status)
    {
        await using var db = sql.NewDb();
        await StatusStats.SlowAsync(db, status, Cancel);
    }
}
