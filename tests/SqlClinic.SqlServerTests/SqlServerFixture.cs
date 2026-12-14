using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

using OrderApi.Data;
using OrderApi.Seeding;

using Testcontainers.MsSql;

[assembly: AssemblyFixture(typeof(SqlClinic.SqlServerTests.SqlServerFixture))]

// Tests read the plan cache and Query Store, which are shared by the whole server, so they run one at a time.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace SqlClinic.SqlServerTests;

/// <summary>
/// One real SQL Server for the whole test run, with the sample's schema and the small seed: the same shape and status
/// skew as the full seed, in seconds.
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    private readonly MsSqlContainer _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
        .WithName($"sqlclinic-test-{Guid.NewGuid().ToString("N")[..8]}")
        .Build();

    public string ConnectionString { get; private set; } = "";

    public SeedData Seed { get; } = SeedData.Generate(SeedSize.Small);

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        ConnectionString = new SqlConnectionStringBuilder(_container.GetConnectionString())
        {
            InitialCatalog = "Orders",
        }.ConnectionString;

        await Seeder.RunAsync(ConnectionString, SeedSize.Small);
    }

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    public OrderDb NewDb(params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<OrderDb>().UseSqlServer(ConnectionString).AddInterceptors(interceptors).Options);

    public OrderDb NewDb(SqlConnection connection) =>
        new(new DbContextOptionsBuilder<OrderDb>().UseSqlServer(connection).Options);

    public async Task<SqlConnection> OpenAsync()
    {
        var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        return connection;
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = await OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = await OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    /// <summary>Empties the plan cache, so the next query compiles for the values it's given.</summary>
    public Task ClearPlanCacheAsync() => ExecuteAsync("DBCC FREEPROCCACHE WITH NO_INFOMSGS");
}
