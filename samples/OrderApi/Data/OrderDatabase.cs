using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace OrderApi.Data;

/// <summary>Creates the sample database: the schema from the EF model, then the settings the clinic relies on.</summary>
public static class OrderDatabase
{
    /// <summary>
    /// The connection string from <c>ConnectionStrings:Orders</c>, or one for the compose SQL Server on localhost, with
    /// the SA password from <c>SQLCLINIC_SA_PASSWORD</c>. The fallback password is the local-only one in
    /// <c>.env.example</c>; it's never used anywhere but a container on this machine.
    /// </summary>
    public static string ConnectionString(IConfiguration configuration)
    {
        var configured = configuration.GetConnectionString("Orders");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        var builder = new SqlConnectionStringBuilder
        {
            DataSource = $"localhost,{configuration["SQLCLINIC_SQL_PORT"] ?? "1433"}",
            InitialCatalog = "Orders",
            UserID = "sa",
            Password = configuration["SQLCLINIC_SA_PASSWORD"] ?? "Clinic-local-only-1",
            TrustServerCertificate = true,
        };
        return builder.ConnectionString;
    }

    public static DbContextOptions<OrderDb> Options(string connectionString) =>
        new DbContextOptionsBuilder<OrderDb>().UseSqlServer(connectionString).Options;

    /// <summary>Drops and recreates the database, with Query Store capturing everything.</summary>
    public static async Task RecreateAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        await using (var db = new OrderDb(Options(connectionString)))
        {
            await db.Database.EnsureDeletedAsync(cancellationToken);
            await db.Database.EnsureCreatedAsync(cancellationToken);
        }

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        foreach (var statement in Settings)
        {
            await using var command = new SqlCommand(statement, connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static readonly string[] Settings =
    [
        // A sample database: nothing to recover, and bulk loads log less.
        "ALTER DATABASE CURRENT SET RECOVERY SIMPLE",

        // Every query, one-minute intervals, so a demo shows up in Query Store within a minute or so.
        "ALTER DATABASE CURRENT SET QUERY_STORE = ON",
        """
        ALTER DATABASE CURRENT SET QUERY_STORE (
            OPERATION_MODE = READ_WRITE,
            QUERY_CAPTURE_MODE = ALL,
            INTERVAL_LENGTH_MINUTES = 1,
            DATA_FLUSH_INTERVAL_SECONDS = 60,
            MAX_STORAGE_SIZE_MB = 512)
        """,

        // SQL Server 2022 can keep several plans for one skewed parameter (parameter-sensitive plan optimisation).
        // Most production databases run at a lower compatibility level where it doesn't exist, so planted problem 4
        // is shown the way they see it. docs/problems/4-parameter-sniffing.md says more.
        "ALTER DATABASE SCOPED CONFIGURATION SET PARAMETER_SENSITIVE_PLAN_OPTIMIZATION = OFF",
    ];
}
