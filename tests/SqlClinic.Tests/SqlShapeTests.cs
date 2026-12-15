using SqlClinic.EfCore;

namespace SqlClinic.Tests;

public sealed class SqlShapeTests
{
    [Theory]
    [InlineData("SELECT * FROM [Orders] WHERE [Id] = 42", "SELECT * FROM [Orders] WHERE [Id] = ?")]
    [InlineData("SELECT 1.5, -3, 2e10", "SELECT ?, -?, ?")]
    [InlineData("WHERE [Name] = 'O''Brien' AND [Note] = N'café'", "WHERE [Name] = ? AND [Note] = ?")]
    [InlineData("WHERE [o].[OrderId] = @__p_0", "WHERE [o].[OrderId] = @?")]
    [InlineData("WHERE [c].[Email] = @email AND [c].[Id] > @p1", "WHERE [c].[Email] = @? AND [c].[Id] > @?")]
    [InlineData("SELECT TOP(@p) [o].[Id] FROM [Orders] AS [o]", "SELECT TOP(@?) [o].[Id] FROM [Orders] AS [o]")]
    [InlineData("SELECT @@ROWCOUNT", "SELECT @@ROWCOUNT")]
    public void Values_and_parameter_names_become_placeholders(string sql, string shape) =>
        Assert.Equal(shape, SqlShape.Normalise(sql));

    [Theory]
    [InlineData("SELECT [t0].[Col2], [Order 3].[x1] FROM [t0]")]
    [InlineData("SELECT \"Table1\".\"Id2\" FROM \"Table1\"")]
    public void Identifiers_with_digits_stay_as_they_are(string sql) =>
        Assert.Equal(sql, SqlShape.Normalise(sql));

    [Fact]
    public void In_lists_of_any_length_are_one_shape()
    {
        var two = SqlShape.Normalise("WHERE [Id] IN (1, 2)");
        var five = SqlShape.Normalise("WHERE [Id] IN (@p0, @p1, @p2, @p3, @p4)");
        var one = SqlShape.Normalise("WHERE [Id] in (7)");

        Assert.Equal("WHERE [Id] IN (...)", two);
        Assert.Equal(two, five);
        Assert.Equal(two, one);
    }

    [Fact]
    public void Comments_and_whitespace_go()
    {
        var sql = """
            -- the order's lines
            SELECT [l].[Id]   /* every column */
            FROM   [OrderLines] AS [l]
                WHERE [l].[OrderId] = @id
            """;

        Assert.Equal("SELECT [l].[Id] FROM [OrderLines] AS [l] WHERE [l].[OrderId] = @?", SqlShape.Normalise(sql));
    }

    [Fact]
    public void The_same_query_with_other_values_has_the_same_shape()
    {
        var first = SqlShape.Normalise("SELECT [l].[Id] FROM [OrderLines] AS [l] WHERE [l].[OrderId] = 17");
        var second = SqlShape.Normalise("SELECT [l].[Id] FROM [OrderLines] AS [l] WHERE [l].[OrderId] = 18003");

        Assert.Equal(first, second);
    }

    [Fact]
    public void Different_queries_have_different_shapes()
    {
        var lines = SqlShape.Normalise("SELECT [l].[Id] FROM [OrderLines] AS [l] WHERE [l].[OrderId] = @p");
        var orders = SqlShape.Normalise("SELECT [o].[Id] FROM [Orders] AS [o] WHERE [o].[CustomerId] = @p");

        Assert.NotEqual(lines, orders);
    }

    [Fact]
    public void A_quote_inside_a_comment_or_a_string_does_not_confuse_it()
    {
        var shape = SqlShape.Normalise("SELECT 'it''s -- not a comment' /* don't */ , [x] FROM [t] -- isn't\nWHERE [y] = 1");

        Assert.Equal("SELECT ? , [x] FROM [t] WHERE [y] = ?", shape);
    }
}
