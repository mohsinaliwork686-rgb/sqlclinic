using SqlClinic.Report;

using static SqlClinic.Tests.Fixtures;

namespace SqlClinic.Tests;

/// <summary>
/// The report's rules on captured plans, the small seed's schema and Query Store numbers like the ones SQL Server
/// recorded for them. Each planted problem's plan is a finding; each fix's plan isn't.
/// </summary>
public sealed class DiagnosisTests
{
    private const string EmailLookup = "(@email nvarchar(200))SELECT TOP(2) [c].[Id] FROM [Customers] AS [c] WHERE [c].[Email] = @email";

    [Fact]
    public void A_scan_of_every_customer_for_one_email_is_a_missing_index_even_without_sql_servers_hint()
    {
        var finding = Assert.Single(Examine(Query(4, EmailLookup, Steady(4, "email-scan", executions: 5, reads: 32))));

        Assert.Equal(FindingKind.MissingIndex, finding.Kind);
        Assert.Equal((Customers, "Email"), (finding.Table, Assert.Single(finding.Columns)));
        Assert.Equal("Missing index on dbo.Customers (Email)", finding.Title);
        Assert.Contains("reads all 2,000 rows to keep about 1", finding.Seen, StringComparison.Ordinal);
        Assert.Contains(finding.Evidence, e => e.Contains("trivial", StringComparison.Ordinal));
        Assert.Contains(finding.Evidence, e => e.Contains("Indexes on dbo.Customers: PK_Customers (Id). None starts with Email.", StringComparison.Ordinal));
        Assert.Equal("CREATE INDEX IX_Customers_Email ON dbo.Customers (Email);", finding.FixCode);
        Assert.Equal((4L, 160d), (finding.QueryId, finding.TotalLogicalReads));
        Assert.StartsWith("SELECT TOP(2)", finding.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void The_same_scan_is_not_a_finding_once_an_index_starts_with_the_email() =>
        Assert.Empty(Examine(Query(4, EmailLookup, Steady(4, "email-scan", 5, 32)), Schema(withEmailIndex: true)));

    [Fact]
    public void A_scan_of_a_small_table_is_not_a_finding() =>
        Assert.Empty(Examine(Query(4, EmailLookup, Steady(4, "email-scan", 5, 32)), options: new ReportOptions { BigTableRows = 5_000 }));

    [Fact]
    public void Datepart_on_the_order_date_stops_a_seek_into_the_index_that_starts_with_it()
    {
        var finding = Assert.Single(Examine(Query(5, "SELECT ... DATEPART", Steady(5, "datepart-scan", 3, 104))));

        Assert.Equal(FindingKind.FunctionOnColumn, finding.Kind);
        Assert.Equal("DATEPART on dbo.Orders.OrderDate stops a seek", finding.Title);
        Assert.Contains("IX_Orders_OrderDate starts with OrderDate, but an index is sorted by the column's values", finding.Seen, StringComparison.Ordinal);
        Assert.Contains("datepart(year,[o].[OrderDate])", finding.Evidence[0], StringComparison.Ordinal);
        Assert.Equal("csharp", finding.FixLanguage);
        Assert.Contains("x.OrderDate >= from && x.OrderDate < to", finding.FixCode, StringComparison.Ordinal);
    }

    [Fact]
    public void An_implicit_conversion_of_the_status_column_stops_a_seek_and_the_fix_names_its_type()
    {
        var finding = Assert.Single(Examine(Query(22, "SELECT ... @status nvarchar", Steady(22, "implicit-conversion", 1, 60))));

        Assert.Equal(FindingKind.FunctionOnColumn, finding.Kind);
        Assert.Equal("CONVERT_IMPLICIT on dbo.Orders.Status stops a seek", finding.Title);
        Assert.Contains(finding.Evidence, e => e.StartsWith("SQL Server's own warning in the plan", StringComparison.Ordinal));
        Assert.Contains("varchar", finding.Fix, StringComparison.Ordinal);
    }

    [Fact]
    public void One_plan_that_reads_ten_pages_for_one_value_and_thirty_thousand_for_another_depends_on_the_value()
    {
        var plan = Ranging(6, "status-lookups", executions: 2, minReads: 10, maxReads: 37_595);

        var finding = Assert.Single(Examine(Query(6, "SELECT ... [o].[Status] = @status", plan)));

        Assert.Equal(FindingKind.ValueDependentPlan, finding.Kind);
        Assert.Equal("The plan depends on the value of @status", finding.Title);
        Assert.Contains("compiled for @status = 'OnHold'", finding.Seen, StringComparison.Ordinal);
        Assert.Contains("between 10 and 37,595 pages a run while returning 1 row each time", finding.Seen, StringComparison.Ordinal);
        Assert.Contains("Key Lookup dbo.Orders (PK_Orders) for Total", finding.Evidence[0], StringComparison.Ordinal);
        Assert.Contains("add the columns the key lookup fetches (Total) to IX_Orders_Status", finding.Fix, StringComparison.Ordinal);
        Assert.StartsWith("CREATE INDEX IX_Orders_Status ON dbo.Orders (Status) INCLUDE (Total)", finding.FixCode, StringComparison.Ordinal);
    }

    [Fact]
    public void Reads_that_range_with_the_rows_returned_are_not_value_dependent() =>
        Assert.Empty(Examine(Query(6, "SELECT ...", Ranging(6, "status-lookups", 10, minReads: 10, maxReads: 37_595, minRows: 4, maxRows: 18_753))));

    [Fact]
    public void A_plan_that_reads_the_same_for_every_value_is_not_value_dependent() =>
        Assert.Empty(Examine(Query(6, "SELECT ...", Ranging(6, "status-lookups", 10, minReads: 10, maxReads: 14))));

    [Fact]
    public void Two_plans_far_apart_in_reads_depend_on_the_value_and_the_scan_plans_hint_is_evidence()
    {
        var lookups = Ranging(1, "status-lookups", executions: 2, minReads: 10, maxReads: 37_595);
        var scan = Steady(2, "status-scan", executions: 2, reads: 154);

        var finding = Assert.Single(Examine(Query(6, "SELECT ...", lookups, scan)));

        Assert.Equal(FindingKind.ValueDependentPlan, finding.Kind);
        Assert.Contains("Query Store has kept 2 plans for query 6", finding.Seen, StringComparison.Ordinal);
        Assert.Contains("compiled for @status = 'Delivered', 154 reads a run", finding.Seen, StringComparison.Ordinal);
        Assert.Contains(finding.Evidence, e => e.Contains("compiled for @status = 'Delivered': an index on dbo.Orders (Status) INCLUDE (Total)", StringComparison.Ordinal));
    }

    [Fact]
    public void A_scan_compiled_for_the_common_status_is_not_a_finding_and_its_hint_is_about_covering()
    {
        // 94% of the rows: a scan is the right plan, and IX_Orders_Status already starts with Status.
        Assert.Empty(Examine(Query(7, "SELECT ...", Steady(7, "status-scan", 2, 154))));
    }

    [Fact]
    public void Sql_servers_hint_for_a_column_no_index_starts_with_is_a_missing_index()
    {
        var finding = Assert.Single(Examine(Query(7, "SELECT ...", Steady(7, "status-scan", 2, 154)), Schema(withStatusIndex: false)));

        Assert.Equal(FindingKind.MissingIndex, finding.Kind);
        Assert.Contains("SQL Server's optimiser wrote into the plan", finding.Seen, StringComparison.Ordinal);
        Assert.Equal("CREATE INDEX IX_Orders_Status ON dbo.Orders (Status) INCLUDE (Total);", finding.FixCode);
    }

    [Fact]
    public void The_description_in_a_list_of_22_products_is_a_large_column_in_a_list()
    {
        var finding = Assert.Single(Examine(Query(7, "SELECT ... [p].[Description]", Ranging(7, "price-list", 3, 46, 46, minRows: 22, maxRows: 22))));

        Assert.Equal(FindingKind.LargeColumnInList, finding.Kind);
        Assert.Equal((Products, "Description"), (finding.Table, Assert.Single(finding.Columns)));
        Assert.Contains("about 22 rows, each with Description (nvarchar(max))", finding.Seen, StringComparison.Ordinal);
        Assert.Contains("4,266 bytes a row", finding.Seen, StringComparison.Ordinal);
        Assert.Equal("Selects 6 of the 6 columns of dbo.Products: Id, Sku, Name, CategoryId, Price, Description.", finding.Evidence[0]);
        Assert.Equal(".Select(x => new { x.Id, x.Sku, x.Name, x.CategoryId, x.Price })", finding.FixCode);
    }

    [Fact]
    public void The_description_for_one_product_is_not_a_list() =>
        Assert.Empty(Examine(Query(7, "SELECT ...", Steady(7, "price-list", 3, 46, rows: 1))));

    [Theory]
    [InlineData("email-seek", 4L)]
    [InlineData("date-range-seek", 6L)]
    [InlineData("status-onhold-constant", 10L)]
    [InlineData("status-delivered-constant", 154L)]
    [InlineData("price-list-fixed", 46L)]
    [InlineData("recent-fixed", 186L)]
    [InlineData("order-lines", 6L)]
    public void No_fix_is_a_finding(string fixture, long reads)
    {
        var rows = fixture is "price-list-fixed" ? 22 : fixture is "recent-fixed" ? 44 : 1;

        Assert.Empty(Examine(Query(1, "SELECT ...", Steady(1, fixture, executions: 5, reads, rows))));
    }

    private static IReadOnlyList<Finding> Examine(
        (SqlClinic.QueryStore.QueryStoreQuery Query, IReadOnlyList<SqlClinic.QueryStore.QueryStorePlan> Plans) query,
        DatabaseSchema? schema = null, ReportOptions? options = null) =>
        Diagnosis.Examine(query.Query, query.Plans, schema ?? Schema(), options);
}
