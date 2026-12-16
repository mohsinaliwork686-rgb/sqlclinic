using OrderApi.Data;

namespace OrderApi.Problems;

/// <summary>
/// One endpoint per planted problem, with its fix next to it at the same path plus <c>/fixed</c>. Each problem's doc
/// is in docs/problems.
/// </summary>
public static class ProblemEndpoints
{
    public static IEndpointRouteBuilder MapProblems(this IEndpointRouteBuilder app)
    {
        // 1. N+1 queries.
        app.MapGet("/orders/recent", async (OrderDb db, int? take, CancellationToken ct) =>
            Results.Ok(await RecentOrders.SlowAsync(db, Math.Clamp(take ?? 50, 1, RecentOrders.MaxTake), ct)));
        app.MapGet("/orders/recent/fixed", async (OrderDb db, int? take, CancellationToken ct) =>
            Results.Ok(await RecentOrders.FixedAsync(db, Math.Clamp(take ?? 50, 1, RecentOrders.MaxTake), ct)));

        // 2. Missing index.
        app.MapGet("/customers/by-email", (OrderDb db, string? email, CancellationToken ct) =>
            ByEmailAsync(email, e => CustomerLookup.SlowAsync(db, e, ct)));
        app.MapGet("/customers/by-email/fixed", (OrderDb db, string? email, CancellationToken ct) =>
            ByEmailAsync(email, e => CustomerLookup.FixedAsync(db, e, ct)));

        // 3. A function on a column.
        app.MapGet("/reports/monthly-sales", (OrderDb db, int year, int month, CancellationToken ct) =>
            MonthAsync(year, month, () => MonthlySales.SlowAsync(db, year, month, ct)));
        app.MapGet("/reports/monthly-sales/fixed", (OrderDb db, int year, int month, CancellationToken ct) =>
            MonthAsync(year, month, () => MonthlySales.FixedAsync(db, year, month, ct)));

        // 4. Parameter sniffing on skewed data.
        app.MapGet("/orders/stats", (OrderDb db, string? status, CancellationToken ct) =>
            StatusAsync(status, s => StatusStats.SlowAsync(db, s, ct)));
        app.MapGet("/orders/stats/fixed", (OrderDb db, string? status, CancellationToken ct) =>
            StatusAsync(status, s => StatusStats.FixedAsync(db, s, ct)));

        // 5. Over-fetching.
        app.MapGet("/products/price-list", async (OrderDb db, int category, CancellationToken ct) =>
            Results.Ok(await PriceList.SlowAsync(db, category, ct)));
        app.MapGet("/products/price-list/fixed", async (OrderDb db, int category, CancellationToken ct) =>
            Results.Ok(await PriceList.FixedAsync(db, category, ct)));

        return app;
    }

    private static async Task<IResult> ByEmailAsync(string? email, Func<string, Task<CustomerSummary?>> find)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return Results.Problem("Give an email, for example ?email=amira.ahmed.1@example.com.", statusCode: 400);
        }

        var customer = await find(email);
        return customer is null ? Results.NotFound() : Results.Ok(customer);
    }

    // The fix makes a DateTime from the year and month, so both are checked before either version runs.
    private static async Task<IResult> MonthAsync(int year, int month, Func<Task<MonthlySalesTotal>> total) =>
        month is < 1 or > 12 || year is < 1900 or > 2100
            ? Results.Problem("Month is 1 to 12, and the year 1900 to 2100.", statusCode: 400)
            : Results.Ok(await total());

    private static async Task<IResult> StatusAsync(string? status, Func<OrderStatus, Task<StatusTotal>> total) =>
        Enum.TryParse<OrderStatus>(status, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? Results.Ok(await total(parsed))
            : Results.Problem($"Status is one of {string.Join(", ", Enum.GetNames<OrderStatus>())}.", statusCode: 400);
}
