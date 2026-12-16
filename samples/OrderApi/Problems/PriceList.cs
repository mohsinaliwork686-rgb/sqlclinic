using Microsoft.EntityFrameworkCore;

using OrderApi.Data;

namespace OrderApi.Problems;

public sealed record PriceListItem(string Sku, string Name, decimal Price);

/// <summary>Planted problem 5, over-fetching: docs/problems/5-over-fetching.md.</summary>
public static class PriceList
{
    /// <summary>
    /// Loads whole products to show three columns, so every product's 1 to 3 KB <c>Description</c> is read, sent and
    /// thrown away.
    /// </summary>
    public static async Task<List<PriceListItem>> SlowAsync(OrderDb db, int categoryId, CancellationToken cancellationToken = default)
    {
        var products = await db.Products
            .AsNoTracking()
            .Where(p => p.CategoryId == categoryId)
            .OrderBy(p => p.Sku)
            .ToListAsync(cancellationToken);

        return products.Select(p => new PriceListItem(p.Sku, p.Name, p.Price)).ToList();
    }

    /// <summary>The fix: select the three columns the list shows, and nothing else.</summary>
    public static Task<List<PriceListItem>> FixedAsync(OrderDb db, int categoryId, CancellationToken cancellationToken = default) =>
        db.Products
            .Where(p => p.CategoryId == categoryId)
            .OrderBy(p => p.Sku)
            .Select(p => new PriceListItem(p.Sku, p.Name, p.Price))
            .ToListAsync(cancellationToken);
}
