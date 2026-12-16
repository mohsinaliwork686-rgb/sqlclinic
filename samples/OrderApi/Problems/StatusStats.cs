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

    /// <summary>
    /// The fix: a plan per status. <see cref="EF.Constant{T}"/> writes the status into the SQL as a literal, so each of
    /// the five statuses is its own query with its own plan, compiled for that value: a seek for the rare ones, a scan
    /// for <c>Delivered</c>. Safe here because the status is an enum with five values, not free text.
    /// </summary>
    public static async Task<StatusTotal> FixedAsync(OrderDb db, OrderStatus status, CancellationToken cancellationToken = default)
    {
        var totals = await db.Orders
            .Where(o => o.Status == EF.Constant(status))
            .GroupBy(o => 1)
            .Select(g => new { Orders = g.Count(), Total = g.Sum(o => o.Total) })
            .SingleOrDefaultAsync(cancellationToken);

        return new StatusTotal(status.ToString(), totals?.Orders ?? 0, totals?.Total ?? 0);
    }
}
