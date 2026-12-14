using Microsoft.EntityFrameworkCore;

using OrderApi.Data;

namespace OrderApi.Problems;

public sealed record StatusTotal(string Status, int Orders, decimal Total);

/// <summary>Planted problem 4, parameter sniffing on skewed data: docs/problems/4-parameter-sniffing.md.</summary>
public static class StatusStats
{
    /// <summary>
    /// Counts and sums the orders with one status. The status is a parameter, so SQL Server compiles one plan for the
    /// first value it sees and reuses it for every other. <c>OnHold</c> matches a handful of rows and <c>Delivered</c>
    /// almost all of them, and no single plan suits both.
    /// </summary>
    public static async Task<StatusTotal> SlowAsync(OrderDb db, OrderStatus status, CancellationToken cancellationToken = default)
    {
        var totals = await db.Orders
            .Where(o => o.Status == status)
            .GroupBy(o => 1)
            .Select(g => new { Orders = g.Count(), Total = g.Sum(o => o.Total) })
            .SingleOrDefaultAsync(cancellationToken);

        return new StatusTotal(status.ToString(), totals?.Orders ?? 0, totals?.Total ?? 0);
    }
}
