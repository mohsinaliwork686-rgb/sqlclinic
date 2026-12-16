using Microsoft.Extensions.DependencyInjection;

using OrderApi.Clinic;
using OrderApi.Data;
using OrderApi.Problems;

using SqlClinic.EfCore;
using SqlClinic.Report;

namespace SqlClinic.SqlServerTests;

/// <summary>
/// The clinic's report against the sample on a real SQL Server: the <c>report</c> command's workload through the API,
/// then Query Store, the plans and the detector put together. It finds each planted problem and none of the fixes.
/// </summary>
public sealed class ReportTests(SqlServerFixture sql)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_report_finds_each_planted_problem_once_and_none_of_the_fixes()
    {
        var (report, scopes) = await ExamineAsync();

        Assert.Equal(5, report.Findings.Count);
        var nPlusOne = Assert.Single(report.Findings, f => f.Kind == FindingKind.NPlusOne);
        Assert.Equal(["GET /orders/recent"], nPlusOne.Scopes);
        Assert.Contains("sent the same query 50 times in one scope", nPlusOne.Seen, StringComparison.Ordinal);

        var missingIndex = Assert.Single(report.Findings, f => f.Kind == FindingKind.MissingIndex);
        Assert.Equal((new TableName("dbo", "Customers"), "Email"), (missingIndex.Table, Assert.Single(missingIndex.Columns)));

        var function = Assert.Single(report.Findings, f => f.Kind == FindingKind.FunctionOnColumn);
        Assert.Equal((new TableName("dbo", "Orders"), "OrderDate"), (function.Table, Assert.Single(function.Columns)));
        Assert.StartsWith("DATEPART", function.Title, StringComparison.Ordinal);

        var sniffing = Assert.Single(report.Findings, f => f.Kind == FindingKind.ValueDependentPlan);
        Assert.Contains("[o].[Status] = @status", sniffing.Sql, StringComparison.Ordinal);
        Assert.Contains("compiled for @status = 'OnHold'", sniffing.Seen, StringComparison.Ordinal);
        Assert.StartsWith("CREATE INDEX IX_Orders_Status ON dbo.Orders (Status) INCLUDE (Total)", sniffing.FixCode, StringComparison.Ordinal);

        var wide = Assert.Single(report.Findings, f => f.Kind == FindingKind.LargeColumnInList);
        Assert.Equal((new TableName("dbo", "Products"), "Description"), (wide.Table, Assert.Single(wide.Columns)));

        // Every statement a fixed endpoint sent was read, and none of them is a finding.
        var fixedShapes = scopes.Where(s => s.Name.EndsWith("/fixed", StringComparison.Ordinal)).SelectMany(s => s.Shapes).Select(s => s.Shape).Distinct().ToList();
        Assert.Equal(5, fixedShapes.Count);
        foreach (var shape in fixedShapes)
        {
            var examined = report.Examined.Where(q => SqlShape.Normalise(q.Statement) == shape).ToList();
            Assert.NotEmpty(examined);
            Assert.All(examined, q => Assert.DoesNotContain(report.Findings, f => f.QueryId == q.QueryId));
        }
    }

    [Fact]
    public async Task Each_finding_points_at_the_slow_endpoints_query()
    {
        var (report, scopes) = await ExamineAsync();

        var slowShapes = scopes.Where(s => !s.Name.EndsWith("/fixed", StringComparison.Ordinal)).SelectMany(s => s.Shapes).Select(s => s.Shape).ToHashSet();
        Assert.All(report.Findings, f => Assert.Contains(SqlShape.Normalise(f.Sql!), slowShapes));
        Assert.All(report.Findings, f => Assert.NotNull(f.QueryId));
    }

    [Fact]
    public async Task Two_plans_for_the_status_query_far_apart_in_reads_are_one_finding_with_both()
    {
        await Examination.ResetAsync(sql.ConnectionString, Cancel);
        await StatusAsync(OrderStatus.OnHold);
        await StatusAsync(OrderStatus.Delivered);
        await sql.ClearPlanCacheAsync();
        await StatusAsync(OrderStatus.Delivered);
        await StatusAsync(OrderStatus.OnHold);

        var report = await new ClinicReporter(sql.ConnectionString).BuildAsync(cancellationToken: Cancel);

        var finding = Assert.Single(report.Findings);
        Assert.Equal(FindingKind.ValueDependentPlan, finding.Kind);
        Assert.Contains("Query Store has kept 2 plans", finding.Seen, StringComparison.Ordinal);
        Assert.Contains("compiled for @status = 'Delivered'", finding.Seen, StringComparison.Ordinal);
        Assert.Contains(finding.Evidence, e => e.Contains("Key Lookup dbo.Orders (PK_Orders) for Total", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_schema_reader_sees_the_tables_their_indexes_and_the_large_column()
    {
        var schema = await DatabaseSchema.ReadAsync(sql.ConnectionString, Cancel);

        var customers = schema.Find(new TableName("dbo", "Customers"))!;
        var copy = schema.Find(new TableName("fixed", "Customers"))!;
        var orders = schema.Find(new TableName("dbo", "Orders"))!;
        var products = schema.Find(new TableName("dbo", "Products"))!;
        Assert.Equal(5, schema.Tables.Count);
        Assert.Equal((sql.Seed.Customers.Count, sql.Seed.Customers.Count), ((int)customers.Rows, (int)copy.Rows));
        Assert.Null(customers.IndexStartingWith("Email"));
        Assert.True(copy.IndexStartingWith("Email")!.IsUnique);
        Assert.Equal(["Total"], orders.IndexStartingWith("OrderDate")!.Included);
        Assert.Equal(["Status"], orders.IndexStartingWith("Status")!.Keys);
        Assert.True(orders.Indexes.Single(i => i.Name == "PK_Orders").IsClustered);
        Assert.Equal(("nvarchar(max)", true), (products.Column("Description")!.Type, products.Column("Description")!.IsLarge));
        Assert.False(products.Column("Name")!.IsLarge);
    }

    [Fact]
    public async Task The_api_writes_the_report_on_what_it_has_seen_so_far()
    {
        await Examination.ResetAsync(sql.ConnectionString, Cancel);
        using var api = new ApiFactory(sql);
        using var client = api.CreateClient();

        await client.GetStringAsync("/orders/recent?take=10", Cancel);
        var response = await client.GetAsync("/clinic/report", Cancel);
        var markdown = await response.Content.ReadAsStringAsync(Cancel);

        Assert.Equal("text/markdown", response.Content.Headers.ContentType!.MediaType);
        Assert.StartsWith("# sqlclinic report", markdown, StringComparison.Ordinal);
        Assert.Contains("## 1. N+1 queries in GET /orders/recent", markdown, StringComparison.Ordinal);
    }

    /// <summary>What the <c>report</c> command does, through the test server instead of a port.</summary>
    private async Task<(ClinicReport Report, IReadOnlyList<ScopeReport> Scopes)> ExamineAsync()
    {
        var emails = await Examination.SampleEmailsAsync(sql.ConnectionString, Cancel);
        await Examination.ResetAsync(sql.ConnectionString, Cancel);
        using var api = new ApiFactory(sql);
        using var client = api.CreateClient();

        await Examination.RunAsync(client, emails, cancellationToken: Cancel);
        var scopes = api.Services.GetRequiredService<NPlusOneDetector>().RecentScopes;
        var report = await new ClinicReporter(sql.ConnectionString).BuildAsync(scopes, Cancel);

        Assert.Equal(5, emails.Count);
        Assert.Equal(Examination.Requests(emails).Count, scopes.Count);
        return (report, scopes);
    }

    private async Task StatusAsync(OrderStatus status)
    {
        await using var db = sql.NewDb();
        await StatusStats.SlowAsync(db, status, Cancel);
    }
}
