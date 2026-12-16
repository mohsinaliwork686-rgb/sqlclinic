using System.Globalization;

using SqlClinic.EfCore;
using SqlClinic.QueryStore;
using SqlClinic.Report;

using static SqlClinic.Tests.Fixtures;

namespace SqlClinic.Tests;

/// <summary>A whole report from captured plans and detector scopes, and the Markdown it writes, without a database.</summary>
public sealed class ReportTests
{
    private const string LinesForOrder = "SELECT [o].[Id], [o].[OrderId], [o].[ProductId], [o].[Quantity], [o].[UnitPrice]\nFROM [OrderLines] AS [o]\nWHERE [o].[OrderId] = @p";

    private static readonly (QueryStoreQuery Query, IReadOnlyList<QueryStorePlan> Plans)[] Workload =
    [
        Query(6, "(@status varchar(12))SELECT TOP(2) COUNT(*) ... WHERE [o].[Status] = @status", Ranging(6, "status-lookups", 6, 10, 37_595)),
        Query(5, "(@year int,@month int)SELECT TOP(2) COUNT(*) ... DATEPART", Steady(5, "datepart-scan", 3, 104)),
        Query(2, "(@p int)" + LinesForOrder, Ranging(2, "order-lines", 150, 4, 10, 1, 4, averageReads: 6.4)),
        Query(4, "(@email nvarchar(200))SELECT TOP(2) [c].[Id] ... WHERE [c].[Email] = @email", Steady(4, "email-scan", 5, 32)),
        Query(7, "(@categoryId int)SELECT [p].[Id], [p].[CategoryId], [p].[Description] ...", Steady(7, "price-list", 3, 46, rows: 22)),
        Query(12, "SELECT TOP(2) COUNT(*) ... WHERE [o].[Status] = 'Delivered'", Steady(12, "status-delivered-constant", 3, 154)),
        Query(9, "(@categoryId int)SELECT [p].[Sku], [p].[Name], [p].[Price] ...", Steady(9, "price-list-fixed", 3, 46, rows: 22)),
        Query(10, "(@from datetime2(7),@to datetime2(7))SELECT TOP(2) COUNT(*) ...", Steady(10, "date-range-seek", 3, 6)),
        Query(11, "SELECT TOP(2) COUNT(*) ... WHERE [o].[Status] = 'OnHold'", Steady(11, "status-onhold-constant", 3, 10)),
        Query(8, "(@email nvarchar(200))SELECT TOP(2) [c].[Id] FROM [fixed].[Customers] ...", Steady(8, "email-seek", 5, 4)),
        Query(99, "SELECT name FROM sys.tables", Steady(99, "email-seek", 1, 1) with { PlanXml = "" }),
    ];

    private static readonly ScopeReport[] Scopes =
    [
        .. Enumerable.Repeat(Scope("GET /orders/recent", lines: 50), 3),
        .. Enumerable.Repeat(Scope("GET /orders/recent/fixed", lines: 0), 3),
    ];

    [Fact]
    public void Each_planted_problem_is_one_finding_costliest_first_and_no_fix_is_one()
    {
        var report = Assemble();

        Assert.Equal(
            [FindingKind.ValueDependentPlan, FindingKind.NPlusOne, FindingKind.FunctionOnColumn, FindingKind.MissingIndex, FindingKind.LargeColumnInList],
            report.Findings.Select(f => f.Kind));
        Assert.Equal([6L, 2L, 5L, 4L, 7L], report.Findings.Select(f => f.QueryId!.Value));
        Assert.True(report.Findings.Zip(report.Findings.Skip(1)).All(p => p.First.TotalLogicalReads >= p.Second.TotalLogicalReads));
    }

    [Fact]
    public void The_n_plus_one_comes_from_the_detector_and_finds_its_query_in_query_store_by_shape()
    {
        var finding = Assemble().Findings.Single(f => f.Kind == FindingKind.NPlusOne);

        Assert.Equal(["GET /orders/recent"], finding.Scopes);
        Assert.Equal(2L, finding.QueryId);
        Assert.Equal("N+1 queries in GET /orders/recent", finding.Title);
        Assert.Contains("sent the same query 50 times in one scope", finding.Seen, StringComparison.Ordinal);
        Assert.Equal("N+1 detector: 3 of 3 scopes for GET /orders/recent had it, 51 commands each, 50 of them this one.", finding.Evidence[0]);
        Assert.StartsWith("Query Store: query 2 ran 150 times", finding.Evidence[1], StringComparison.Ordinal);
        Assert.Equal(
            "Its plan isn't the problem: every run seeks (Index Seek dbo.OrderLines (IX_OrderLines_OrderId), Key Lookup " +
            "dbo.OrderLines (PK_OrderLines)). The count is, and only the commands show it.",
            finding.Evidence[2]);
        Assert.Equal(LinesForOrder, finding.Sql);
    }

    [Fact]
    public void Queries_that_read_no_user_table_are_left_out_and_the_rest_are_listed_with_their_operators()
    {
        var report = Assemble();

        Assert.Equal(10, report.Examined.Count);
        Assert.DoesNotContain(report.Examined, q => q.QueryId == 99);
        var fixedLookup = report.Examined.Single(q => q.QueryId == 8);
        Assert.Equal(["Index Seek fixed.Customers (IX_Customers_Email)", "Key Lookup fixed.Customers (PK_Customers)"], fixedLookup.Operators);
        Assert.Equal("SELECT TOP(2) [c].[Id] FROM [fixed].[Customers] ...", fixedLookup.Statement);
    }

    [Fact]
    public void Sql_servers_hint_on_a_query_with_no_finding_is_a_note_that_says_why()
    {
        var delivered = Assemble().Examined.Single(q => q.QueryId == 12);

        var note = Assert.Single(delivered.Notes);
        Assert.Equal(
            "SQL Server's plan suggests an index on dbo.Orders (Status) INCLUDE (Total), estimated 83% cheaper. " +
            "IX_Orders_Status already starts with Status, so it's about covering the query.",
            note);
    }

    [Fact]
    public void Only_the_top_queries_asked_for_are_examined() =>
        Assert.Equal([6L, 5L, 2L], Assemble(new ReportOptions { TopQueries = 3 }).Examined.Select(q => q.QueryId));

    [Fact]
    public void The_markdown_has_a_summary_and_a_section_per_finding_with_what_was_seen_evidence_and_a_fix()
    {
        var md = MarkdownReport.Write(Assemble());

        Assert.StartsWith("# sqlclinic report\n\n`Orders` on `localhost,1433`, 2026-12-16 15:00 UTC.", md.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("top 10 queries in Query Store by total logical reads, and 6 scopes from the N+1 detector.", md, StringComparison.Ordinal);
        Assert.Contains("**5 findings**, costliest first:", md, StringComparison.Ordinal);
        Assert.Contains("| 1 | Plan depends on the value | dbo.Orders (@status), query 6 |", md, StringComparison.Ordinal);
        Assert.Contains("| 2 | N+1 queries | GET /orders/recent, query 2 |", md, StringComparison.Ordinal);
        Assert.Contains("| 4 | Missing index | dbo.Customers (Email), query 4 |", md, StringComparison.Ordinal);
        for (var i = 1; i <= 5; i++)
        {
            Assert.Contains($"\n## {i}. ", md.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        }

        Assert.Equal(5, Count(md, "**What was seen.**"));
        Assert.Equal(5, Count(md, "**Evidence.**"));
        Assert.Equal(5, Count(md, "**Suggested fix.**"));
        Assert.Contains("```sql\nCREATE INDEX IX_Customers_Email ON dbo.Customers (Email);\n```", md.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_markdown_lists_what_was_looked_at_and_points_each_query_at_its_finding()
    {
        var md = MarkdownReport.Write(Assemble()).ReplaceLineEndings("\n");

        Assert.Contains("- **Query 6**, finding 1: 6 runs, 18,802 reads and 1.00 ms a run, 1 plan; Index Seek dbo.Orders (IX_Orders_Status), Key Lookup dbo.Orders (PK_Orders).", md, StringComparison.Ordinal);
        Assert.Contains("- **Query 8**, no finding: 5 runs, 4 reads and 1.00 ms a run, 1 plan;", md, StringComparison.Ordinal);
        Assert.Contains("  `SELECT TOP(2) [c].[Id] FROM [fixed].[Customers] ...`", md, StringComparison.Ordinal);
        Assert.Contains("  - SQL Server's plan suggests an index on dbo.Orders (Status) INCLUDE (Total)", md, StringComparison.Ordinal);
    }

    [Fact]
    public void Numbers_are_written_the_same_in_any_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var md = MarkdownReport.Write(Assemble());

            Assert.Contains("between 10 and 37,595 pages a run", md, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void A_report_with_nothing_found_says_so()
    {
        var report = ClinicReporter.Assemble("localhost", "Orders", At, Schema(), [Workload[^2]], [], new ReportOptions());

        var md = MarkdownReport.Write(report);

        Assert.Contains("**No findings.**", md, StringComparison.Ordinal);
        Assert.Contains("- **Query 8**, no finding", md, StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_statement_keeps_its_start_and_its_where_clause_on_one_line()
    {
        const string Delivered = "SELECT TOP(2) COUNT(*) AS [Orders], COALESCE(SUM([o0].[Total]), 0.0) AS [Total]\nFROM (\n" +
            "    SELECT [o].[Total], 1 AS [Key]\n    FROM [Orders] AS [o]\n    WHERE [o].[Status] = 'Delivered'\n) AS [o0]\nGROUP BY [o0].[Key]";

        Assert.Equal(
            "SELECT TOP(2) COUNT(*) AS [Orders], COALES... WHERE [o].[Status] = 'Delivered' ) AS [o0] GROUP BY [o0].[Key]",
            Text.OneLine(Delivered));
        Assert.Equal("SELECT 1 FROM [Orders] WHERE [Id] = @p", Text.OneLine("SELECT 1\n  FROM [Orders]\n  WHERE [Id] = @p"));
    }

    private static ClinicReport Assemble(ReportOptions? options = null) =>
        ClinicReporter.Assemble("localhost,1433", "Orders", At, Schema(), Workload, Scopes, options);

    private static ScopeReport Scope(string name, int lines)
    {
        var orders = new ShapeCount(SqlShape.Normalise("SELECT TOP(@p) [o].[Id] FROM [Orders] AS [o]"), 1, "SELECT TOP(@p) [o].[Id] FROM [Orders] AS [o]");
        if (lines == 0)
        {
            return new ScopeReport(name, 1, [orders], []);
        }

        var shape = SqlShape.Normalise(LinesForOrder);
        return new ScopeReport(name, lines + 1, [new ShapeCount(shape, lines, LinesForOrder), orders], [new NPlusOneFinding(name, shape, lines, LinesForOrder)]);
    }

    private static int Count(string text, string part) => (text.Length - text.Replace(part, "", StringComparison.Ordinal).Length) / part.Length;
}
