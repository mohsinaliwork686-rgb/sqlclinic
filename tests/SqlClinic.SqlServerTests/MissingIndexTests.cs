using System.Net;
using System.Net.Http.Json;

using OrderApi.Problems;

namespace SqlClinic.SqlServerTests;

/// <summary>Problem 2: docs/problems/2-missing-index.md.</summary>
public sealed class MissingIndexTests(SqlServerFixture sql)
{
    [Fact]
    public async Task No_index_on_customers_starts_with_email()
    {
        var indexes = await sql.ScalarAsync<int>(
            """
            SELECT COUNT(*) FROM sys.index_columns AS ic
            JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE ic.object_id = OBJECT_ID('dbo.Customers') AND c.name = 'Email' AND ic.key_ordinal = 1
            """);

        Assert.Equal(0, indexes);
    }

    [Fact]
    public async Task Finding_a_customer_by_email_scans_every_customer()
    {
        await sql.ClearPlanCacheAsync();
        var customer = sql.Seed.Customers[1_234];
        await using (var db = sql.NewDb())
        {
            var found = await CustomerLookup.SlowAsync(db, customer.Email, TestContext.Current.CancellationToken);
            Assert.Equal(customer.Id, found!.Id);
        }

        var plan = Assert.Single(await sql.FindAsync("FROM [Customers]", "[Email] = @"));
        Assert.Contains(new PlanOperator("Clustered Index Scan", "Customers", "PK_Customers"), plan.Operators);
        Assert.DoesNotContain(plan.Operators, op => op.Operation.Contains("Seek", StringComparison.Ordinal));

        // A one-table query gets a trivial plan, and trivial plans skip the missing-index check, so SQL Server says
        // nothing about the index it needed. The report has to work it out from the scan and its predicate.
        Assert.Contains("StatementOptmLevel=\"TRIVIAL\"", plan.PlanXml, StringComparison.Ordinal);
        Assert.DoesNotContain("<MissingIndexes>", plan.PlanXml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_endpoint_finds_the_customer_or_answers_404()
    {
        using var api = new ApiFactory(sql);
        using var client = api.CreateClient();
        var customer = sql.Seed.Customers[42];

        var found = await client.GetFromJsonAsync<CustomerSummary>($"/customers/by-email?email={customer.Email}", TestContext.Current.CancellationToken);
        var missing = await client.GetAsync("/customers/by-email?email=nobody@example.com", TestContext.Current.CancellationToken);

        Assert.Equal(customer.Id, found!.Id);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
