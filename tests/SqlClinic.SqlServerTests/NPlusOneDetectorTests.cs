using System.Net.Http.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using OrderApi.Problems;

using SqlClinic.EfCore;

namespace SqlClinic.SqlServerTests;

/// <summary>The N+1 detector against the planted problem and its fixes, on a real SQL Server.</summary>
public sealed class NPlusOneDetectorTests(SqlServerFixture sql)
{
    [Theory]
    [InlineData(5)]
    [InlineData(20)]
    [InlineData(50)]
    public async Task It_finds_the_planted_n_plus_one_with_the_exact_count(int take)
    {
        var (report, orders) = await RunAsync(db => RecentOrders.SlowAsync(db, take, TestContext.Current.CancellationToken));

        Assert.Equal(take, orders.Count);
        Assert.Equal(take + 1, report.Commands);
        var finding = Assert.Single(report.Findings);
        Assert.Equal(take, finding.Count);
        Assert.Contains("FROM [OrderLines]", finding.SampleSql, StringComparison.Ordinal);
        Assert.Contains("@?", finding.Shape, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_short_of_the_threshold_is_not_flagged()
    {
        var (report, _) = await RunAsync(db => RecentOrders.SlowAsync(db, 4, TestContext.Current.CancellationToken));

        Assert.Equal(5, report.Commands);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public async Task The_projection_fix_is_one_command_and_not_flagged()
    {
        var (report, orders) = await RunAsync(db => RecentOrders.FixedAsync(db, 50, TestContext.Current.CancellationToken));

        Assert.Equal(50, orders.Count);
        Assert.Equal(1, report.Commands);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public async Task Eager_loading_is_one_command_and_split_eager_loading_is_two_and_neither_is_flagged()
    {
        var (single, _) = await RunAsync(db => RecentWithLines(db).ToListAsync(TestContext.Current.CancellationToken));
        var (split, _) = await RunAsync(db => RecentWithLines(db).AsSplitQuery().ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal((1, 0), (single.Commands, single.Findings.Count));
        Assert.Equal((2, 0), (split.Commands, split.Findings.Count));
    }

    [Fact]
    public async Task The_fix_returns_what_the_slow_version_does()
    {
        await using var db = sql.NewDb();

        var slow = await RecentOrders.SlowAsync(db, 30, TestContext.Current.CancellationToken);
        var fixedOrders = await RecentOrders.FixedAsync(db, 30, TestContext.Current.CancellationToken);

        Assert.Equal(slow.Select(o => o.Id), fixedOrders.Select(o => o.Id));
        Assert.All(slow.Zip(fixedOrders), pair =>
        {
            Assert.Equal((pair.First.OrderDate, pair.First.Status, pair.First.Total), (pair.Second.OrderDate, pair.Second.Status, pair.Second.Total));
            Assert.Equal(pair.First.Lines, pair.Second.Lines);
        });
    }

    [Fact]
    public async Task In_the_api_each_request_is_a_scope_and_only_the_slow_endpoint_is_flagged()
    {
        using var api = new ApiFactory(sql);
        using var client = api.CreateClient();
        var detector = api.Services.GetRequiredService<NPlusOneDetector>();

        await client.GetStringAsync("/orders/recent?take=10", TestContext.Current.CancellationToken);
        await client.GetStringAsync("/orders/recent/fixed?take=10", TestContext.Current.CancellationToken);
        var listed = await client.GetFromJsonAsync<List<NPlusOneFinding>>("/clinic/n-plus-one", TestContext.Current.CancellationToken);

        var slow = detector.RecentScopes.Single(r => r.Name == "GET /orders/recent");
        var fixedScope = detector.RecentScopes.Single(r => r.Name == "GET /orders/recent/fixed");
        Assert.Equal(11, slow.Commands);
        Assert.Equal(10, Assert.Single(slow.Findings).Count);
        Assert.Equal(1, fixedScope.Commands);
        Assert.Empty(fixedScope.Findings);
        Assert.Equal("GET /orders/recent", Assert.Single(listed!).Scope);
    }

    private static IQueryable<OrderApi.Data.Order> RecentWithLines(OrderApi.Data.OrderDb db) =>
        db.Orders.Include(o => o.Lines).OrderByDescending(o => o.OrderDate).ThenByDescending(o => o.Id).Take(50);

    private async Task<(ScopeReport Report, T Result)> RunAsync<T>(Func<OrderApi.Data.OrderDb, Task<T>> work)
    {
        var detector = new NPlusOneDetector();
        await using var db = sql.NewDb(new NPlusOneInterceptor(detector));

        T result;
        using (detector.BeginScope("test"))
        {
            result = await work(db);
        }

        return (Assert.Single(detector.RecentScopes), result);
    }
}
