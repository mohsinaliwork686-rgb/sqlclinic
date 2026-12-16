using System.Net.Http.Json;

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
    public async Task The_fix_seeks_the_same_index_for_one_month_and_agrees()
    {
        await sql.ClearPlanCacheAsync();
        MonthlySalesTotal slow, fixedTotal;
        await using (var db = sql.NewDb())
        {
            slow = await MonthlySales.SlowAsync(db, 2025, 3, TestContext.Current.CancellationToken);
            fixedTotal = await MonthlySales.FixedAsync(db, 2025, 3, TestContext.Current.CancellationToken);
        }

        var plan = Assert.Single(await sql.FindAsync("SUM([o0].[Total])", "[o].[OrderDate] >= @"));
        Assert.Contains(new PlanOperator("Index Seek", "Orders", "IX_Orders_OrderDate"), plan.Operators);
        Assert.DoesNotContain(plan.Operators, op => op.Operation.Contains("Scan", StringComparison.Ordinal));
        Assert.Equal(slow, fixedTotal);
        Assert.True(slow.Orders > 0);
    }

    [Theory]
    [InlineData(2024, 7)]
    [InlineData(2023, 1)]
    [InlineData(2025, 12)]
    public async Task The_fix_counts_the_first_and_last_moments_of_the_month_once(int year, int month)
    {
        await using var db = sql.NewDb();

        var fixedTotal = await MonthlySales.FixedAsync(db, year, month, TestContext.Current.CancellationToken);

        var expected = sql.Seed.Orders.Where(o => o.OrderDate.Year == year && o.OrderDate.Month == month).ToList();
        Assert.Equal((expected.Count, expected.Sum(o => o.Total)), (fixedTotal.Orders, fixedTotal.Total));
    }

    [Theory]
    [InlineData("/reports/monthly-sales")]
    [InlineData("/reports/monthly-sales/fixed")]
    public async Task The_endpoint_matches_the_seed(string path)
    {
        using var api = new ApiFactory(sql);
        using var client = api.CreateClient();

        var sales = await client.GetFromJsonAsync<MonthlySalesTotal>($"{path}?year=2024&month=7", TestContext.Current.CancellationToken);
        var badMonth = await client.GetAsync($"{path}?year=2024&month=13", TestContext.Current.CancellationToken);

        var expected = sql.Seed.Orders.Where(o => o.OrderDate.Year == 2024 && o.OrderDate.Month == 7).ToList();
        Assert.Equal(expected.Count, sales!.Orders);
        Assert.Equal(expected.Sum(o => o.Total), sales.Total);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, badMonth.StatusCode);
    }
}
