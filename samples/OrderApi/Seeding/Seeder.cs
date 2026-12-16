using System.Data;
using System.Diagnostics;

using Microsoft.Data.SqlClient;

using OrderApi.Data;

namespace OrderApi.Seeding;

/// <summary>Recreates the database and bulk-loads <see cref="SeedData"/> with <see cref="SqlBulkCopy"/>.</summary>
public static class Seeder
{
    private const int ChunkSize = 50_000;

    public static async Task<SeedReport> RunAsync(
        string connectionString, SeedSize size, TextWriter? log = null, CancellationToken cancellationToken = default)
    {
        var total = Stopwatch.StartNew();
        log?.WriteLine($"Making {size.Customers:N0} customers, {size.Products:N0} products and {size.Orders:N0} orders...");
        var data = SeedData.Generate(size);
        var generated = total.Elapsed;

        log?.WriteLine($"Generated {data.TotalRows:N0} rows in {generated.TotalSeconds:N1}s. Recreating the database...");
        await OrderDatabase.RecreateAsync(connectionString, cancellationToken);

        var load = Stopwatch.StartNew();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        // Parents first: the foreign keys are checked as rows arrive, so they stay trusted.
        await WriteAsync(connection, "Customers", data.Customers, CustomerColumns, log, cancellationToken);
        await WriteAsync(connection, "Products", data.Products, ProductColumns, log, cancellationToken);
        await WriteAsync(connection, "Orders", data.Orders, OrderColumns, log, cancellationToken);
        await WriteAsync(connection, "OrderLines", data.Lines, LineColumns, log, cancellationToken);
        await CopyCustomersAsync(connection, log, cancellationToken);
        var loaded = load.Elapsed;

        // Rows arrive in id order, so an index on anything else (a date, a customer) fills in random order, splits its
        // pages and ends up half empty: bigger than the table itself. Rebuilt, it's as full as a maintained table's, and
        // the optimiser weighs the indexes the way it would in production. Then full statistics, so plans don't depend
        // on when auto-update happens to run.
        log?.WriteLine("Rebuilding indexes and updating statistics...");
        foreach (var table in new[] { "dbo.Customers", "dbo.Products", "dbo.Orders", "dbo.OrderLines", "fixed.Customers" })
        {
            foreach (var sql in new[] { $"ALTER INDEX ALL ON {table} REBUILD", $"UPDATE STATISTICS {table} WITH FULLSCAN" })
            {
                await using var command = new SqlCommand(sql, connection) { CommandTimeout = 600 };
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        var report = new SeedReport(data.TotalRows, generated, loaded, total.Elapsed);
        log?.WriteLine($"Seeded {report.Rows:N0} rows in {report.Total.TotalSeconds:N1}s (bulk load {report.Load.TotalSeconds:N1}s).");
        return report;
    }

    private static async Task WriteAsync<T>(
        SqlConnection connection, string table, IReadOnlyList<T> rows, Column<T>[] columns, TextWriter? log,
        CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        using var bulk = new SqlBulkCopy(connection, SqlBulkCopyOptions.CheckConstraints | SqlBulkCopyOptions.TableLock, null)
        {
            DestinationTableName = $"dbo.{table}",
            BulkCopyTimeout = 0,
            BatchSize = ChunkSize,
        };
        foreach (var column in columns)
        {
            bulk.ColumnMappings.Add(column.Name, column.Name);
        }

        using var chunk = new DataTable();
        foreach (var column in columns)
        {
            chunk.Columns.Add(column.Name, column.Type);
        }

        for (var start = 0; start < rows.Count; start += ChunkSize)
        {
            chunk.Clear();
            var end = Math.Min(start + ChunkSize, rows.Count);
            for (var i = start; i < end; i++)
            {
                var values = new object[columns.Length];
                for (var c = 0; c < columns.Length; c++)
                {
                    values[c] = columns[c].Value(rows[i]);
                }

                chunk.Rows.Add(values);
            }

            await bulk.WriteToServerAsync(chunk, cancellationToken);
        }

        log?.WriteLine($"  {table}: {rows.Count:N0} rows in {timer.Elapsed.TotalSeconds:N1}s");
    }

    /// <summary>
    /// Problem 2's fix reads <c>fixed.Customers</c>: the same rows as <c>dbo.Customers</c>, plus the index on
    /// <c>Email</c>. Copied on the server, so the two tables can't drift apart.
    /// </summary>
    private static async Task CopyCustomersAsync(SqlConnection connection, TextWriter? log, CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        await using var command = new SqlCommand(
            """
            INSERT INTO fixed.Customers WITH (TABLOCK) (Id, Name, Email, Country, CreatedAt)
            SELECT Id, Name, Email, Country, CreatedAt FROM dbo.Customers
            """,
            connection)
        {
            CommandTimeout = 600,
        };
        var rows = await command.ExecuteNonQueryAsync(cancellationToken);
        log?.WriteLine($"  fixed.Customers: {rows:N0} rows copied in {timer.Elapsed.TotalSeconds:N1}s, for problem 2's fix");
    }

    private sealed record Column<T>(string Name, Type Type, Func<T, object> Value);

    private static readonly Column<Customer>[] CustomerColumns =
    [
        new("Id", typeof(int), c => c.Id),
        new("Name", typeof(string), c => c.Name),
        new("Email", typeof(string), c => c.Email),
        new("Country", typeof(string), c => c.Country),
        new("CreatedAt", typeof(DateTime), c => c.CreatedAt),
    ];

    private static readonly Column<Product>[] ProductColumns =
    [
        new("Id", typeof(int), p => p.Id),
        new("Sku", typeof(string), p => p.Sku),
        new("Name", typeof(string), p => p.Name),
        new("CategoryId", typeof(int), p => p.CategoryId),
        new("Price", typeof(decimal), p => p.Price),
        new("Description", typeof(string), p => p.Description),
    ];

    private static readonly Column<Order>[] OrderColumns =
    [
        new("Id", typeof(int), o => o.Id),
        new("CustomerId", typeof(int), o => o.CustomerId),
        new("OrderDate", typeof(DateTime), o => o.OrderDate),
        new("Status", typeof(string), o => o.Status.ToString()),
        new("Total", typeof(decimal), o => o.Total),
    ];

    private static readonly Column<OrderLine>[] LineColumns =
    [
        new("Id", typeof(int), l => l.Id),
        new("OrderId", typeof(int), l => l.OrderId),
        new("ProductId", typeof(int), l => l.ProductId),
        new("Quantity", typeof(int), l => l.Quantity),
        new("UnitPrice", typeof(decimal), l => l.UnitPrice),
    ];
}

public sealed record SeedReport(int Rows, TimeSpan Generate, TimeSpan Load, TimeSpan Total);
