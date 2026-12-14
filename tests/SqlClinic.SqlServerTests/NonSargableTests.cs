using System.Net.Http.Json;

using Microsoft.EntityFrameworkCore;

using OrderApi.Problems;

namespace SqlClinic.SqlServerTests;

/// <summary>Problem 3: docs/problems/3-function-on-column.md.</summary>
public sealed class NonSargableTests(SqlServerFixture sql)
{
    [Fact]
    public async Task Monthly_sales_scans_the_whole_order_date_index()
    {
        await sql.ClearPlanCacheAsync();
        await using (var db = sql.NewDb())
        {
            await MonthlySales.SlowAsync(db, 2025, 3, TestContext.Current.CancellationToken);
        }

        var plan = Assert.Single(await sql.FindAsync("DATEPART(year, [o].[OrderDate])"));
        Assert.Contains(new PlanOperator("Index Scan", "Orders", "IX_Orders_OrderDate"), plan.Operators);
        Assert.DoesNotContain(plan.Operators, op => op.Operation.Contains("Seek", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_same_month_as_a_range_seeks_the_same_index_and_agrees()
    {
        await sql.ClearPlanCacheAsync();
        var from = new DateTime(2025, 3, 1);
        var to = from.AddMonths(1);
        MonthlySalesTotal slow;
        int orders;
        decimal total;
        await using (var db = sql.NewDb())
        {
            slow = await MonthlySales.SlowAsync(db, 2025, 3, TestContext.Current.CancellationToken);
            var month = db.Orders.Where(o => o.OrderDate >= from && o.OrderDate < to);
            orders = await month.CountAsync(TestContext.Current.CancellationToken);
            total = await month.SumAsync(o => o.Total, TestContext.Current.CancellationToken);
        }

        var plan = (await sql.FindAsync("SUM([o].[Total])", "[o].[OrderDate] >= @")).First();
        Assert.Contains(new PlanOperator("Index Seek", "Orders", "IX_Orders_OrderDate"), plan.Operators);
        Assert.Equal((orders, total), (slow.Orders, slow.Total));
        Assert.True(slow.Orders > 0);
    }

    [Fact]
    public async Task The_endpoint_matches_the_seed()
    {
        using var api = new ApiFactory(sql);
        using var client = api.CreateClient();

        var sales = await client.GetFromJsonAsync<MonthlySalesTotal>("/reports/monthly-sales?year=2024&month=7", TestContext.Current.CancellationToken);

        var expected = sql.Seed.Orders.Where(o => o.OrderDate.Year == 2024 && o.OrderDate.Month == 7).ToList();
        Assert.Equal(expected.Count, sales!.Orders);
        Assert.Equal(expected.Sum(o => o.Total), sales.Total);
    }
}
