using Microsoft.EntityFrameworkCore;

using OrderApi.Data;

namespace OrderApi.Problems;

public sealed record RecentOrder(int Id, DateTime OrderDate, string Status, decimal Total, IReadOnlyList<RecentOrderLine> Lines);

public sealed record RecentOrderLine(int ProductId, int Quantity, decimal UnitPrice);

/// <summary>Planted problem 1, N+1 queries: docs/problems/1-n-plus-one.md.</summary>
public static class RecentOrders
{
    public const int MaxTake = 200;

    /// <summary>One query for the orders, then one more for each order's lines: <c>take + 1</c> commands.</summary>
    public static async Task<List<RecentOrder>> SlowAsync(OrderDb db, int take, CancellationToken cancellationToken = default)
    {
        var orders = await db.Orders
            .OrderByDescending(o => o.OrderDate)
            .ThenByDescending(o => o.Id)
            .Take(take)
            .ToListAsync(cancellationToken);

        foreach (var order in orders)
        {
            // The planted problem: explicit loading inside a loop is a round trip per order.
            await db.Entry(order).Collection(o => o.Lines).LoadAsync(cancellationToken);
        }

        return orders.Select(ToRecentOrder).ToList();
    }

    /// <summary>The fix: project the orders and their lines in one query, one command whatever <c>take</c> is.</summary>
    public static Task<List<RecentOrder>> FixedAsync(OrderDb db, int take, CancellationToken cancellationToken = default) =>
        db.Orders
            .OrderByDescending(o => o.OrderDate)
            .ThenByDescending(o => o.Id)
            .Take(take)
            .Select(o => new RecentOrder(
                o.Id, o.OrderDate, o.Status.ToString(), o.Total,
                o.Lines.OrderBy(l => l.Id).Select(l => new RecentOrderLine(l.ProductId, l.Quantity, l.UnitPrice)).ToList()))
            .ToListAsync(cancellationToken);

    private static RecentOrder ToRecentOrder(Order order) =>
        new(order.Id, order.OrderDate, order.Status.ToString(), order.Total,
            order.Lines.OrderBy(l => l.Id).Select(l => new RecentOrderLine(l.ProductId, l.Quantity, l.UnitPrice)).ToList());
}
