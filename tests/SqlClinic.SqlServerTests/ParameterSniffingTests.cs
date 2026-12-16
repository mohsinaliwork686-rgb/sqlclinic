using System.Net;
using System.Net.Http.Json;

using OrderApi.Data;
using OrderApi.Problems;

namespace SqlClinic.SqlServerTests;

/// <summary>Problem 4: docs/problems/4-parameter-sniffing.md.</summary>
public sealed class ParameterSniffingTests(SqlServerFixture sql)
{
    private static readonly string[] StatsQuery = ["FROM [Orders]", "[Status] = @"];

    [Fact]
    public async Task Compiled_for_the_rare_status_the_plan_seeks_and_looks_up_and_is_reused_for_the_common_one()
    {
        await sql.ClearPlanCacheAsync();

        await RunAsync(OrderStatus.OnHold);
        await RunAsync(OrderStatus.Delivered);

        var plan = Assert.Single(await sql.FindAsync(StatsQuery));
        Assert.Equal(2, plan.Executions);
        Assert.Contains(new PlanOperator("Index Seek", "Orders", "IX_Orders_Status"), plan.Operators);
        Assert.Contains(plan.Operators, op => op is { Operation: "Key Lookup", Table: "Orders" });
    }

    [Fact]
    public async Task Compiled_for_the_common_status_the_plan_scans_instead()
    {
        await sql.ClearPlanCacheAsync();

        await RunAsync(OrderStatus.Delivered);
        await RunAsync(OrderStatus.OnHold);

        var plan = Assert.Single(await sql.FindAsync(StatsQuery));
        Assert.Equal(2, plan.Executions);
        Assert.Contains(plan.Operators, op => op is { Operation: "Clustered Index Scan", Table: "Orders" });
        Assert.DoesNotContain(plan.Operators, op => op.Operation == "Key Lookup");
    }

    [Fact]
    public async Task The_common_status_reads_far_more_through_the_borrowed_plan_than_through_its_own()
    {
        await sql.ClearPlanCacheAsync();
        await RunAsync(OrderStatus.OnHold);
        await RunAsync(OrderStatus.Delivered);
        var borrowed = Assert.Single(await sql.FindAsync(StatsQuery)).LastLogicalReads;

        await sql.ClearPlanCacheAsync();
        await RunAsync(OrderStatus.Delivered);
        var own = Assert.Single(await sql.FindAsync(StatsQuery)).LastLogicalReads;

        Assert.True(borrowed > own * 10, $"Delivered read {borrowed:N0} pages through OnHold's plan and {own:N0} through its own.");
    }

    [Fact]
    public async Task Both_plans_give_the_same_answer()
    {
        var delivered = sql.Seed.Orders.Where(o => o.Status == OrderStatus.Delivered).ToList();

        await sql.ClearPlanCacheAsync();
        await RunAsync(OrderStatus.OnHold);
        var throughLookups = await RunAsync(OrderStatus.Delivered);
        await sql.ClearPlanCacheAsync();
        var throughScan = await RunAsync(OrderStatus.Delivered);

        Assert.Equal(new StatusTotal("Delivered", delivered.Count, delivered.Sum(o => o.Total)), throughLookups);
        Assert.Equal(throughLookups, throughScan);
    }

    [Theory]
    [InlineData(OrderStatus.OnHold, OrderStatus.Delivered)]
    [InlineData(OrderStatus.Delivered, OrderStatus.OnHold)]
    public async Task The_fix_gives_each_status_its_own_plan_whichever_comes_first(OrderStatus first, OrderStatus second)
    {
        await sql.ClearPlanCacheAsync();

        await RunFixedAsync(first);
        await RunFixedAsync(second);

        var onHold = Assert.Single(await sql.FindAsync("FROM [Orders]", "[Status] = 'OnHold'"));
        var delivered = Assert.Single(await sql.FindAsync("FROM [Orders]", "[Status] = 'Delivered'"));
        Assert.Contains(new PlanOperator("Index Seek", "Orders", "IX_Orders_Status"), onHold.Operators);
        Assert.Contains(onHold.Operators, op => op.Operation == "Key Lookup");
        Assert.Contains(delivered.Operators, op => op is { Operation: "Clustered Index Scan", Table: "Orders" });
        Assert.DoesNotContain(delivered.Operators, op => op.Operation == "Key Lookup");
        Assert.Empty(await sql.FindAsync("FROM [Orders]", "[Status] = @"));
    }

    [Fact]
    public async Task The_fix_agrees_with_the_slow_version_for_every_status()
    {
        foreach (var status in Enum.GetValues<OrderStatus>())
        {
            var expected = sql.Seed.Orders.Where(o => o.Status == status).ToList();

            var fixedTotal = await RunFixedAsync(status);

            Assert.Equal(new StatusTotal(status.ToString(), expected.Count, expected.Sum(o => o.Total)), fixedTotal);
            Assert.Equal(fixedTotal, await RunAsync(status));
        }
    }

    [Theory]
    [InlineData("/orders/stats")]
    [InlineData("/orders/stats/fixed")]
    public async Task The_endpoint_answers_per_status_and_refuses_an_unknown_one(string path)
    {
        using var api = new ApiFactory(sql);
        using var client = api.CreateClient();

        var onHold = await client.GetFromJsonAsync<StatusTotal>($"{path}?status=onhold", TestContext.Current.CancellationToken);
        var unknown = await client.GetAsync($"{path}?status=lost", TestContext.Current.CancellationToken);

        Assert.Equal(sql.Seed.Orders.Count(o => o.Status == OrderStatus.OnHold), onHold!.Orders);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    private async Task<StatusTotal> RunAsync(OrderStatus status)
    {
        await using var db = sql.NewDb();
        return await StatusStats.SlowAsync(db, status, TestContext.Current.CancellationToken);
    }

    private async Task<StatusTotal> RunFixedAsync(OrderStatus status)
    {
        await using var db = sql.NewDb();
        return await StatusStats.FixedAsync(db, status, TestContext.Current.CancellationToken);
    }
}
