using Microsoft.Data.SqlClient;

namespace OrderApi.Clinic;

/// <summary>
/// The <c>report</c> command's workload: every planted problem's endpoint and its fix, called the way a few users
/// would call them, through the real HTTP pipeline so the N+1 detector sees each request as its own scope.
/// </summary>
public static class Examination
{
    /// <summary>Every endpoint the workload calls, slow and fixed, in order.</summary>
    public static IReadOnlyList<string> Requests(IReadOnlyList<string> emails)
    {
        var requests = new List<string>();
        void Both(string path, string query)
        {
            requests.Add($"{path}?{query}");
            requests.Add($"{path}/fixed?{query}");
        }

        // 1. N+1 queries: three pages of the 50 most recent orders.
        for (var i = 0; i < 3; i++)
        {
            Both("/orders/recent", "take=50");
        }

        // 2. Missing index: a few customers by email.
        foreach (var email in emails)
        {
            Both("/customers/by-email", $"email={Uri.EscapeDataString(email)}");
        }

        // 3. A function on a column: the first quarter of 2025, a month at a time.
        for (var month = 1; month <= 3; month++)
        {
            Both("/reports/monthly-sales", $"year=2025&month={month}");
        }

        // 4. Parameter sniffing: the rare status first, as after a restart, then the others. The slow endpoint compiles
        // one plan for OnHold and reuses it for Delivered; the fix compiles one per status.
        foreach (var status in new[] { "OnHold", "Delivered", "Shipped", "Pending", "Cancelled" })
        {
            Both("/orders/stats", $"status={status}");
        }

        // 5. Over-fetching: three categories' price lists.
        foreach (var category in new[] { 3, 7, 11 })
        {
            Both("/products/price-list", $"category={category}");
        }

        return requests;
    }

    /// <summary>A few real emails, spread across the customers, for the lookups.</summary>
    public static async Task<IReadOnlyList<string>> SampleEmailsAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(
            "SELECT Email FROM dbo.Customers WHERE Id % 397 = 0 ORDER BY Id OFFSET 0 ROWS FETCH NEXT 5 ROWS ONLY", connection);
        var emails = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            emails.Add(reader.GetString(0));
        }

        return emails;
    }

    /// <summary>
    /// Empties Query Store and this database's plan cache, so the report shows only the workload, and the plan for
    /// problem 4 is compiled for the value the workload sends first. The sample's database is thrown away and rebuilt,
    /// never kept; don't point this at a database whose Query Store history you want.
    /// </summary>
    public static async Task ResetAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        foreach (var sql in new[] { "ALTER DATABASE CURRENT SET QUERY_STORE CLEAR", "ALTER DATABASE SCOPED CONFIGURATION CLEAR PROCEDURE_CACHE" })
        {
            await using var command = new SqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    /// <summary>Calls every request in <see cref="Requests"/>, one at a time, and fails on any answer but 200.</summary>
    public static async Task RunAsync(HttpClient client, IReadOnlyList<string> emails, TextWriter? log = null, CancellationToken cancellationToken = default)
    {
        var requests = Requests(emails);
        foreach (var request in requests)
        {
            using var response = await client.GetAsync(new Uri(request, UriKind.Relative), cancellationToken);
            response.EnsureSuccessStatusCode();
        }

        log?.WriteLine($"Called {requests.Count} endpoints, every problem and its fix.");
    }
}
