using OrderApi.Data;
using OrderApi.Seeding;

namespace SqlClinic.Tests;

public sealed class SeedDataTests
{
    private static readonly SeedData Small = SeedData.Generate(SeedSize.Small);

    [Fact]
    public void The_same_seed_makes_the_same_rows()
    {
        var again = SeedData.Generate(SeedSize.Small);

        Assert.Equal(Small.TotalRows, again.TotalRows);
        Assert.Equal(Small.Customers.Select(c => (c.Email, c.Country, c.CreatedAt)), again.Customers.Select(c => (c.Email, c.Country, c.CreatedAt)));
        Assert.Equal(Small.Products.Select(p => (p.Sku, p.Price, p.Description)), again.Products.Select(p => (p.Sku, p.Price, p.Description)));
        Assert.Equal(Small.Orders.Select(o => (o.CustomerId, o.OrderDate, o.Status, o.Total)), again.Orders.Select(o => (o.CustomerId, o.OrderDate, o.Status, o.Total)));
        Assert.Equal(Small.Lines.Select(l => (l.OrderId, l.ProductId, l.Quantity)), again.Lines.Select(l => (l.OrderId, l.ProductId, l.Quantity)));
    }

    [Fact]
    public void Another_seed_makes_other_rows()
    {
        var other = SeedData.Generate(SeedSize.Small with { RandomSeed = 7 });

        Assert.NotEqual(Small.Orders.Select(o => o.OrderDate), other.Orders.Select(o => o.OrderDate));
    }

    [Fact]
    public void Sizes_are_what_was_asked_for()
    {
        Assert.Equal(SeedSize.Small.Customers, Small.Customers.Count);
        Assert.Equal(SeedSize.Small.Products, Small.Products.Count);
        Assert.Equal(SeedSize.Small.Orders, Small.Orders.Count);
    }

    [Fact]
    public void Status_is_skewed_the_way_problem_4_needs()
    {
        var byStatus = Small.Orders.GroupBy(o => o.Status).ToDictionary(g => g.Key, g => g.Count());

        Assert.Equal(SeedSize.Small.Orders / SeedSize.OnHoldEvery, byStatus[OrderStatus.OnHold]);
        Assert.InRange(byStatus[OrderStatus.Delivered] / (double)Small.Orders.Count, 0.92, 0.96);
        Assert.All(Enum.GetValues<OrderStatus>(), status => Assert.True(byStatus.ContainsKey(status), $"No {status} orders"));
    }

    [Fact]
    public void Every_order_has_lines_and_its_total_is_their_sum()
    {
        var lines = Small.Lines.ToLookup(l => l.OrderId);

        Assert.All(Small.Orders, order =>
        {
            var own = lines[order.Id].ToList();
            Assert.InRange(own.Count, 1, SeedSize.MaxLinesPerOrder);
            Assert.Equal(own.Sum(l => l.UnitPrice * l.Quantity), order.Total);
        });
    }

    [Fact]
    public void Ids_are_one_to_n_and_references_point_at_rows_that_exist()
    {
        Assert.Equal(Enumerable.Range(1, Small.Lines.Count), Small.Lines.Select(l => l.Id));
        Assert.All(Small.Orders, o => Assert.InRange(o.CustomerId, 1, Small.Customers.Count));
        Assert.All(Small.Lines, l => Assert.InRange(l.ProductId, 1, Small.Products.Count));
    }

    [Fact]
    public void Emails_are_unique_and_descriptions_are_wide()
    {
        Assert.Equal(Small.Customers.Count, Small.Customers.Select(c => c.Email).Distinct().Count());
        Assert.All(Small.Products, p => Assert.InRange(p.Description.Length, 1_000, 3_000));
    }

    [Fact]
    public void Order_dates_fall_in_the_three_seeded_years()
    {
        Assert.All(Small.Orders, o => Assert.InRange(o.OrderDate, SeedData.FirstOrderDate, SeedData.LastOrderDate));
        Assert.Equal([2023, 2024, 2025], Small.Orders.Select(o => o.OrderDate.Year).Distinct().Order());
    }

    [Fact]
    public void The_full_size_is_about_a_million_rows()
    {
        var full = SeedSize.Full;
        var expectedLines = full.Orders * (1 + SeedSize.MaxLinesPerOrder) / 2.0;

        Assert.InRange(full.Customers + full.Products + full.Orders + expectedLines, 950_000, 1_050_000);
    }
}
