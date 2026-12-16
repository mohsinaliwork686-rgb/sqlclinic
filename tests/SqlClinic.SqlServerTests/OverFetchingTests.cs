using System.Net.Http.Json;

using Microsoft.Data.SqlClient;

using OrderApi.Problems;

namespace SqlClinic.SqlServerTests;

/// <summary>Problem 5: docs/problems/5-over-fetching.md.</summary>
public sealed class OverFetchingTests(SqlServerFixture sql)
{
    private const int Category = 3;

    [Fact]
    public async Task The_price_list_receives_more_than_ten_times_the_bytes_it_needs()
    {
        await using var connection = await sql.OpenAsync();
        connection.StatisticsEnabled = true;
        await using var db = sql.NewDb(connection);

        connection.ResetStatistics();
        var slow = await PriceList.SlowAsync(db, Category, TestContext.Current.CancellationToken);
        var slowBytes = BytesReceived(connection);

        connection.ResetStatistics();
        var needed = await PriceList.FixedAsync(db, Category, TestContext.Current.CancellationToken);
        var neededBytes = BytesReceived(connection);

        Assert.Equal(needed, slow);
        Assert.True(slowBytes > neededBytes * 10, $"The price list received {slowBytes:N0} bytes; its three columns are {neededBytes:N0}.");
    }

    [Fact]
    public async Task The_price_list_selects_the_description()
    {
        await sql.ClearPlanCacheAsync();
        await using (var db = sql.NewDb())
        {
            await PriceList.SlowAsync(db, Category, TestContext.Current.CancellationToken);
        }

        var plan = Assert.Single(await sql.FindAsync("FROM [Products]", "[CategoryId] = @"));
        Assert.Contains("[p].[Description]", plan.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_fix_selects_only_the_three_columns()
    {
        await sql.ClearPlanCacheAsync();
        await using (var db = sql.NewDb())
        {
            await PriceList.FixedAsync(db, Category, TestContext.Current.CancellationToken);
        }

        var plan = Assert.Single(await sql.FindAsync("FROM [Products]", "[CategoryId] = @"));
        Assert.Contains("SELECT [p].[Sku], [p].[Name], [p].[Price]\nFROM [Products]", plan.Text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.DoesNotContain("Description", plan.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/products/price-list")]
    [InlineData("/products/price-list/fixed")]
    public async Task The_endpoint_lists_the_category_in_sku_order(string path)
    {
        using var api = new ApiFactory(sql);
        using var client = api.CreateClient();

        var items = await client.GetFromJsonAsync<List<PriceListItem>>($"{path}?category={Category}", TestContext.Current.CancellationToken);

        var expected = sql.Seed.Products.Where(p => p.CategoryId == Category).OrderBy(p => p.Sku, StringComparer.Ordinal).ToList();
        Assert.Equal(expected.Select(p => p.Sku), items!.Select(i => i.Sku));
    }

    private static long BytesReceived(SqlConnection connection) => (long)connection.RetrieveStatistics()["BytesReceived"]!;
}
