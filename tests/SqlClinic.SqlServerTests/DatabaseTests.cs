namespace SqlClinic.SqlServerTests;

/// <summary>The sample database is what the problems and the clinic rely on.</summary>
public sealed class DatabaseTests(SqlServerFixture sql)
{
    [Theory]
    [InlineData("Customers")]
    [InlineData("Products")]
    [InlineData("Orders")]
    [InlineData("OrderLines")]
    public async Task Every_seeded_row_is_there(string table)
    {
        var expected = table switch
        {
            "Customers" => sql.Seed.Customers.Count,
            "Products" => sql.Seed.Products.Count,
            "Orders" => sql.Seed.Orders.Count,
            _ => sql.Seed.Lines.Count,
        };

        Assert.Equal(expected, await sql.ScalarAsync<int>($"SELECT COUNT(*) FROM dbo.{table}"));
    }

    [Fact]
    public async Task Foreign_keys_are_trusted_after_the_bulk_load()
    {
        var untrusted = await sql.ScalarAsync<int>("SELECT COUNT(*) FROM sys.foreign_keys WHERE is_not_trusted = 1");
        var total = await sql.ScalarAsync<int>("SELECT COUNT(*) FROM sys.foreign_keys");

        Assert.Equal(0, untrusted);
        Assert.Equal(3, total);
    }

    [Fact]
    public async Task Query_store_is_on_and_captures_every_query()
    {
        var state = await sql.ScalarAsync<string>("SELECT actual_state_desc + ' ' + query_capture_mode_desc FROM sys.database_query_store_options");

        Assert.Equal("READ_WRITE ALL", state);
    }

    [Fact]
    public async Task Parameter_sensitive_plans_are_off_so_problem_4_shows()
    {
        var value = await sql.ScalarAsync<object>("SELECT value FROM sys.database_scoped_configurations WHERE name = 'PARAMETER_SENSITIVE_PLAN_OPTIMIZATION'");

        Assert.Equal(0, Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture));
    }
}
