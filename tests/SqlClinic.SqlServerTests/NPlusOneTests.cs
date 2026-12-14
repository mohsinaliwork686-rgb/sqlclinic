using System.Net.Http.Json;

using OrderApi.Problems;

namespace SqlClinic.SqlServerTests;

/// <summary>Problem 1: docs/problems/1-n-plus-one.md.</summary>
public sealed class NPlusOneTests(SqlServerFixture sql)
{
    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(50)]
    public async Task Recent_orders_sends_one_command_for_the_list_and_one_per_order(int take)
    {
        var counter = new CommandCounter();
        await using var db = sql.NewDb(counter);

        var orders = await RecentOrders.SlowAsync(db, take, TestContext.Current.CancellationToken);

        Assert.Equal(take, orders.Count);
        Assert.Equal(take + 1, counter.Commands.Count);
        Assert.Equal(take, counter.Commands.Count(c => c.Contains("FROM [OrderLines]", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Every_order_comes_back_with_all_its_lines()
    {
        await using var db = sql.NewDb();

        var orders = await RecentOrders.SlowAsync(db, 50, TestContext.Current.CancellationToken);

        var expected = sql.Seed.Orders.OrderByDescending(o => o.OrderDate).ThenByDescending(o => o.Id).Take(50).ToList();
        var lines = sql.Seed.Lines.ToLookup(l => l.OrderId);
        Assert.Equal(expected.Select(o => o.Id), orders.Select(o => o.Id));
        Assert.All(orders, o => Assert.Equal(lines[o.Id].Count(), o.Lines.Count));
    }

    [Fact]
    public async Task The_endpoint_answers_with_the_orders_asked_for()
    {
        using var api = new ApiFactory(sql);
        using var client = api.CreateClient();

        var orders = await client.GetFromJsonAsync<List<RecentOrder>>("/orders/recent?take=5", TestContext.Current.CancellationToken);

        Assert.Equal(5, orders!.Count);
        Assert.All(orders, o => Assert.NotEmpty(o.Lines));
    }
}
