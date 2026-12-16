using Microsoft.EntityFrameworkCore;

using OrderApi.Data;

namespace OrderApi.Problems;

public sealed record CustomerSummary(int Id, string Name, string Email, string Country);

/// <summary>Planted problem 2, a missing index: docs/problems/2-missing-index.md.</summary>
public static class CustomerLookup
{
    /// <summary>Finds a customer by email. Nothing indexes <c>Email</c>, so SQL Server reads every customer.</summary>
    public static Task<CustomerSummary?> SlowAsync(OrderDb db, string email, CancellationToken cancellationToken = default) =>
        db.Customers
            .AsNoTracking()
            .Where(c => c.Email == email)
            .Select(c => new CustomerSummary(c.Id, c.Name, c.Email, c.Country))
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    /// The fix: the same query on <c>fixed.Customers</c>, the same rows with a unique index on <c>Email</c>, so SQL
    /// Server seeks to the one customer.
    /// </summary>
    public static Task<CustomerSummary?> FixedAsync(OrderDb db, string email, CancellationToken cancellationToken = default) =>
        db.IndexedCustomers
            .AsNoTracking()
            .Where(c => c.Email == email)
            .Select(c => new CustomerSummary(c.Id, c.Name, c.Email, c.Country))
            .SingleOrDefaultAsync(cancellationToken);
}
