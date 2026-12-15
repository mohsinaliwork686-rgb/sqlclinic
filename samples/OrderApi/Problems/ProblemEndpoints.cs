using OrderApi.Data;

namespace OrderApi.Problems;

/// <summary>One endpoint per planted problem. Each one's doc is in docs/problems.</summary>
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
        app.MapGet("/customers/by-email", async (OrderDb db, string? email, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(email))
            {
                return Results.Problem("Give an email, for example ?email=amira.ahmed.1@example.com.", statusCode: 400);
            }

            var customer = await CustomerLookup.SlowAsync(db, email, ct);
            return customer is null ? Results.NotFound() : Results.Ok(customer);
        });

        // 3. A function on a column.
        app.MapGet("/reports/monthly-sales", async (OrderDb db, int year, int month, CancellationToken ct) =>
            month is < 1 or > 12
                ? Results.Problem("Month is 1 to 12.", statusCode: 400)
                : Results.Ok(await MonthlySales.SlowAsync(db, year, month, ct)));

        // 4. Parameter sniffing on skewed data.
        app.MapGet("/orders/stats", async (OrderDb db, string? status, CancellationToken ct) =>
            Enum.TryParse<OrderStatus>(status, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
                ? Results.Ok(await StatusStats.SlowAsync(db, parsed, ct))
                : Results.Problem($"Status is one of {string.Join(", ", Enum.GetNames<OrderStatus>())}.", statusCode: 400));

        // 5. Over-fetching.
        app.MapGet("/products/price-list", async (OrderDb db, int category, CancellationToken ct) =>
            Results.Ok(await PriceList.SlowAsync(db, category, ct)));

        return app;
    }
}
