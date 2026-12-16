using SqlClinic.Report;

using static SqlClinic.Tests.Fixtures;

namespace SqlClinic.Tests;

/// <summary>Reading plans SQL Server 2022 wrote for the sample's queries, without a database.</summary>
public sealed class ShowPlanTests
{
    [Fact]
    public void The_email_lookup_is_a_trivial_scan_of_every_customer_with_the_email_as_its_predicate()
    {
        var plan = Read("email-scan");

        var scan = Assert.Single(plan.Accesses);
        Assert.True(plan.IsTrivial);
        Assert.Empty(plan.MissingIndexes);
        Assert.Equal(("Clustered Index Scan", Customers, "PK_Customers"), (scan.Operation, scan.Table, scan.Index));
        Assert.True(scan.IsScan);
        Assert.Equal((2_000d, 1d), (scan.TableRows, scan.EstimatedRows));
        Assert.Equal("[c].[Email]=[@email]", scan.Predicate);
        Assert.Equal(["Email"], scan.PredicateColumns);
        Assert.Empty(scan.WrappedColumns);
        Assert.Equal("@email = N'priya.wright.42@example.com'", plan.CompiledFor);
    }

    [Fact]
    public void The_monthly_report_wraps_the_order_date_in_datepart_and_scans_its_index()
    {
        var plan = Read("datepart-scan");

        var scan = Assert.Single(plan.Accesses);
        Assert.Equal(("Index Scan", "IX_Orders_OrderDate"), (scan.Operation, scan.Index));
        Assert.Equal([new WrappedColumn("OrderDate", "DATEPART")], scan.WrappedColumns);
        Assert.Empty(scan.PredicateColumns);
        Assert.Equal("datepart(year,[o].[OrderDate])=[@year] AND datepart(month,[o].[OrderDate])=[@month]", scan.Predicate);
        Assert.Equal("@month = (3), @year = (2025)", plan.CompiledFor);
    }

    [Fact]
    public void A_conversion_on_a_count_or_a_parameter_is_not_a_conversion_on_a_column()
    {
        // The monthly report's plan converts its COUNT(*) with CONVERT_IMPLICIT, outside any predicate; the range fix
        // compares the column with parameters as they are. Neither wraps a column.
        var plan = Read("date-range-seek");

        var seek = Assert.Single(plan.Accesses);
        Assert.Equal("Index Seek", seek.Operation);
        Assert.Null(seek.Predicate);
        Assert.Empty(seek.WrappedColumns);
        Assert.Contains("CONVERT_IMPLICIT", Plan("datepart-scan"), StringComparison.Ordinal);
        Assert.DoesNotContain(Read("datepart-scan").Accesses.SelectMany(a => a.WrappedColumns), w => w.Function == "CONVERT_IMPLICIT");
    }

    [Fact]
    public void Compiled_for_the_rare_status_the_plan_seeks_and_looks_up_the_total_for_each_row()
    {
        var plan = Read("status-lookups");

        Assert.Equal(["Index Seek", "Key Lookup"], plan.Accesses.Select(a => a.Operation));
        var lookup = plan.Accesses[1];
        Assert.True(lookup.IsLookup);
        Assert.Equal(("PK_Orders", 4d), (lookup.Index, lookup.EstimatedExecutions));
        Assert.Equal(["Total"], lookup.OutputColumns);
        Assert.Equal("@status = 'OnHold'", plan.CompiledFor);
        Assert.Empty(plan.MissingIndexes);
    }

    [Fact]
    public void Compiled_for_the_common_status_the_plan_scans_and_carries_sql_servers_hint()
    {
        var plan = Read("status-scan");

        var scan = Assert.Single(plan.Accesses);
        Assert.Equal(("Clustered Index Scan", 18_753d, 20_000d), (scan.Operation, scan.EstimatedRows, scan.TableRows));
        Assert.Equal(["Status"], scan.PredicateColumns);
        var hint = Assert.Single(plan.MissingIndexes);
        Assert.Equal((Orders, 82.9288), (hint.Table, hint.Impact));
        Assert.Equal(["Status"], hint.Equality);
        Assert.Empty(hint.Inequality);
        Assert.Equal(["Total"], hint.Include);
        Assert.Equal("dbo.Orders (Status) INCLUDE (Total)", hint.ToString());
    }

    [Fact]
    public void An_implicit_conversion_of_a_column_is_a_wrapped_column_and_sql_server_warns_it_may_stop_a_seek()
    {
        var plan = Read("implicit-conversion");

        var scan = plan.Accesses.Single(a => a.IsScan);
        Assert.Equal(("Index Scan", "IX_Orders_Status"), (scan.Operation, scan.Index));
        Assert.Equal([new WrappedColumn("Status", "CONVERT_IMPLICIT")], scan.WrappedColumns);
        var warning = Assert.Single(plan.ConvertWarnings);
        Assert.Equal("Seek Plan", warning.Issue);
        Assert.Contains("CONVERT_IMPLICIT(nvarchar(12),[o].[Status],0)", warning.Expression, StringComparison.Ordinal);
    }

    [Fact]
    public void A_conversion_in_the_select_list_is_only_a_cardinality_warning_and_wraps_nothing_in_a_predicate()
    {
        var plan = Read("recent-fixed");

        Assert.Equal("Cardinality Estimate", Assert.Single(plan.ConvertWarnings).Issue);
        Assert.All(plan.Accesses, a => Assert.Empty(a.WrappedColumns));
        Assert.DoesNotContain(plan.Accesses, a => a.Predicate is not null);
    }

    [Fact]
    public void The_price_list_returns_the_description_and_the_fix_does_not()
    {
        var slow = Read("price-list");
        var fixedPlan = Read("price-list-fixed");

        Assert.Contains(new PlanColumn(Products, "Description"), slow.Output);
        Assert.Equal(["Sku", "Name", "Price"], fixedPlan.Output.Select(c => c.Column));
        Assert.True(slow.OutputRowSize > fixedPlan.OutputRowSize * 10, $"{slow.OutputRowSize} and {fixedPlan.OutputRowSize} bytes a row.");
    }

    [Fact]
    public void The_fixes_seek()
    {
        Assert.Equal(["Index Seek", "Key Lookup"], Read("email-seek").Accesses.Select(a => a.Operation));
        Assert.Equal("fixed.Customers", Read("email-seek").Accesses[0].Table.ToString());
        Assert.Equal(["Index Seek"], Read("date-range-seek").Accesses.Select(a => a.Operation));
        Assert.Equal(["Index Seek", "Key Lookup"], Read("status-onhold-constant").Accesses.Select(a => a.Operation));
        Assert.Empty(Read("status-onhold-constant").Parameters);
    }

    [Theory]
    [InlineData("[Orders].[dbo].[Orders].[Status] as [o].[Status]='Delivered'", "[o].[Status]='Delivered'")]
    [InlineData("[Orders].[dbo].[Orders].[Status]=[@s]", "[dbo].[Orders].[Status]=[@s]")]
    [InlineData("[@status]", "[@status]")]
    public void Four_part_names_shorten_to_the_alias_or_the_table(string expression, string readable) =>
        Assert.Equal(readable, ShowPlan.Readable(expression));
}
