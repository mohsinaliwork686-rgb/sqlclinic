using SqlClinic.QueryStore;
using SqlClinic.Report;

namespace SqlClinic.Tests;

/// <summary>
/// Plans captured from SQL Server 2022 on the small seed (in Plans/), the sample's schema as the small seed has it, and
/// Query Store numbers to go with them, so the report's rules can be tested without a database.
/// </summary>
internal static class Fixtures
{
    public static string Plan(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Plans", name + ".xml"));

    public static ShowPlan Read(string name) => ShowPlan.Parse(Plan(name));

    public static readonly TableName Customers = new("dbo", "Customers");
    public static readonly TableName FixedCustomers = new("fixed", "Customers");
    public static readonly TableName Products = new("dbo", "Products");
    public static readonly TableName Orders = new("dbo", "Orders");
    public static readonly TableName OrderLines = new("dbo", "OrderLines");

    /// <summary>The sample's tables and indexes, as <c>DatabaseSchema.ReadAsync</c> reads them after the small seed.</summary>
    public static DatabaseSchema Schema(bool withEmailIndex = false, bool withStatusIndex = true)
    {
        IndexInfo Pk(string table) => new($"PK_{table}", IsClustered: true, IsUnique: true, ["Id"], []);
        IndexInfo Ix(string table, string column, params string[] include) => new($"IX_{table}_{column}", false, false, [column], include);

        ColumnInfo[] customerColumns =
        [
            new("Id", "int", false), new("Name", "nvarchar", false), new("Email", "nvarchar", false),
            new("Country", "char", false), new("CreatedAt", "datetime2", false),
        ];

        return new DatabaseSchema(
        [
            new TableInfo(Customers, 2_000, customerColumns,
                withEmailIndex ? [Pk("Customers"), Ix("Customers", "Email")] : [Pk("Customers")]),
            new TableInfo(FixedCustomers, 2_000, customerColumns,
                [Pk("Customers"), new IndexInfo("IX_Customers_Email", false, true, ["Email"], [])]),
            new TableInfo(Products, 500,
                [
                    new("Id", "int", false), new("CategoryId", "int", false), new("Description", "nvarchar(max)", true),
                    new("Name", "nvarchar", false), new("Price", "decimal", false), new("Sku", "varchar", false),
                ],
                [Pk("Products"), Ix("Products", "CategoryId")]),
            new TableInfo(Orders, 20_000,
                [
                    new("Id", "int", false), new("CustomerId", "int", false), new("OrderDate", "datetime2", false),
                    new("Status", "varchar", false), new("Total", "decimal", false),
                ],
                withStatusIndex
                    ? [Pk("Orders"), Ix("Orders", "CustomerId"), Ix("Orders", "OrderDate", "Total"), Ix("Orders", "Status")]
                    : [Pk("Orders"), Ix("Orders", "CustomerId"), Ix("Orders", "OrderDate", "Total")]),
            new TableInfo(OrderLines, 50_034,
                [
                    new("Id", "int", false), new("OrderId", "int", false), new("ProductId", "int", false),
                    new("Quantity", "int", false), new("UnitPrice", "decimal", false),
                ],
                [Pk("OrderLines"), Ix("OrderLines", "OrderId"), Ix("OrderLines", "ProductId")]),
        ]);
    }

    /// <summary>A plan with steady numbers: every run read the same pages and returned the same rows.</summary>
    public static QueryStorePlan Steady(long planId, string fixture, long executions, long reads, long rows = 1) =>
        Ranging(planId, fixture, executions, reads, reads, rows, rows);

    /// <summary>A plan whose reads (and rows) ranged between runs.</summary>
    public static QueryStorePlan Ranging(
        long planId, string fixture, long executions, long minReads, long maxReads, long minRows = 1, long maxRows = 1, double? averageReads = null) =>
        new(planId, QueryId: 1, executions, AverageDurationMs: 1, AverageCpuMs: 1, averageReads ?? (minReads + maxReads) / 2.0,
            MaxDurationMs: 2, FirstExecution: At, LastExecution: At, IsForced: false, Plan(fixture))
        {
            MinLogicalReads = minReads,
            MaxLogicalReads = maxReads,
            AverageRows = (minRows + maxRows) / 2.0,
            MinRows = minRows,
            MaxRows = maxRows,
        };

    /// <summary>A query with its plans, its totals made from them the way Query Store adds them up.</summary>
    public static (QueryStoreQuery Query, IReadOnlyList<QueryStorePlan> Plans) Query(long id, string text, params QueryStorePlan[] plans)
    {
        var query = new QueryStoreQuery(
            id, text, plans.Sum(p => p.Executions),
            TotalDurationMs: plans.Sum(p => p.AverageDurationMs * p.Executions),
            TotalCpuMs: plans.Sum(p => p.AverageCpuMs * p.Executions),
            TotalLogicalReads: plans.Sum(p => p.AverageLogicalReads * p.Executions),
            plans.Length, At);
        return (query, [.. plans.Select(p => p with { QueryId = id })]);
    }

    public static readonly DateTimeOffset At = new(2026, 12, 16, 15, 0, 0, TimeSpan.Zero);
}
