using Microsoft.EntityFrameworkCore;

using OrderApi.Data;

namespace OrderApi.Problems;

public sealed record MonthlySalesTotal(int Year, int Month, int Orders, decimal Total);

/// <summary>Planted problem 3, a function on a column: docs/problems/3-function-on-column.md.</summary>
public static class MonthlySales
{
    /// <summary>
    /// Filters on <c>OrderDate.Year</c> and <c>OrderDate.Month</c>, which EF Core turns into <c>DATEPART</c> on the
    /// column. The index on <c>OrderDate</c> covers the query, but SQL Server can't seek into it through a function.
    /// </summary>
    public static async Task<MonthlySalesTotal> SlowAsync(OrderDb db, int year, int month, CancellationToken cancellationToken = default)
    {
        var totals = await db.Orders
            .Where(o => o.OrderDate.Year == year && o.OrderDate.Month == month)
            .GroupBy(o => 1)
            .Select(g => new { Orders = g.Count(), Total = g.Sum(o => o.Total) })
            .SingleOrDefaultAsync(cancellationToken);

        return new MonthlySalesTotal(year, month, totals?.Orders ?? 0, totals?.Total ?? 0);
    }
}
