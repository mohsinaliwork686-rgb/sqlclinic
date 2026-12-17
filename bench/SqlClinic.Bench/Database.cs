using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

using OrderApi.Data;
using OrderApi.Seeding;

namespace SqlClinic.Bench;

/// <summary>The sample's database, found the way the API finds it.</summary>
internal static class Database
{
    /// <summary>
    /// The API's connection string: <c>ConnectionStrings__Orders</c> if it's set, otherwise the compose SQL Server on
    /// localhost with <c>SQLCLINIC_SA_PASSWORD</c>. BenchmarkDotNet runs each benchmark in its own process, which
    /// inherits the environment, so every process finds the same database.
    /// </summary>
    public static string ConnectionString() =>
        OrderDatabase.ConnectionString(new ConfigurationBuilder().AddEnvironmentVariables().Build());

    public static DbContextOptions<OrderDb> Options(string connectionString) => OrderDatabase.Options(connectionString);

    /// <summary>The numbers are only worth having on the full seed, so stop early on anything smaller.</summary>
    public static async Task CheckFullSeedAsync(string connectionString, TextWriter log)
    {
        var expected = SeedSize.Full;
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT (SELECT COUNT(*) FROM dbo.Customers), (SELECT COUNT(*) FROM dbo.Products), (SELECT COUNT(*) FROM dbo.Orders)",
            connection);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        var (customers, products, orders) = (reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));

        if (customers != expected.Customers || products != expected.Products || orders != expected.Orders)
        {
            throw new InvalidOperationException(
                $"The database has {customers:N0} customers, {products:N0} products and {orders:N0} orders, not the full seed's "
                + $"{expected.Customers:N0}, {expected.Products:N0} and {expected.Orders:N0}. "
                + "Run `dotnet run --project samples/OrderApi -- seed` first.");
        }

        log.WriteLine($"Full seed: {customers:N0} customers, {products:N0} products, {orders:N0} orders.");
    }

    /// <summary>Empties the plan cache for this database only, as a restart would.</summary>
    public static async Task ClearPlanCacheAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("ALTER DATABASE SCOPED CONFIGURATION CLEAR PROCEDURE_CACHE", connection);
        await command.ExecuteNonQueryAsync();
    }
}
