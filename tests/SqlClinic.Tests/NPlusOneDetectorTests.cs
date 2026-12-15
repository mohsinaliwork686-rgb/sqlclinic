using SqlClinic.EfCore;

namespace SqlClinic.Tests;

/// <summary>The detector's counting, without a database: commands go straight to <c>Record</c>.</summary>
public sealed class NPlusOneDetectorTests
{
    private const string LinesFor = "SELECT [l].[Id] FROM [OrderLines] AS [l] WHERE [l].[OrderId] = @id";

    [Fact]
    public void A_shape_repeated_to_the_threshold_is_a_finding_with_its_count_and_a_sample()
    {
        var detector = new NPlusOneDetector();

        ScopeReport report;
        using (var scope = detector.BeginScope("recent orders"))
        {
            detector.Record("SELECT TOP(@p) [o].[Id] FROM [Orders] AS [o]");
            for (var i = 0; i < 5; i++)
            {
                detector.Record(LinesFor);
            }

            scope.Dispose();
            report = scope.Report!;
        }

        Assert.Equal(6, report.Commands);
        var finding = Assert.Single(report.Findings);
        Assert.Equal(("recent orders", 5, LinesFor), (finding.Scope, finding.Count, finding.SampleSql));
        Assert.Equal(SqlShape.Normalise(LinesFor), finding.Shape);
    }

    [Fact]
    public void One_short_of_the_threshold_is_not_a_finding()
    {
        var detector = new NPlusOneDetector(new NPlusOneOptions { MinRepeats = 5 });

        using (detector.BeginScope("four"))
        {
            for (var i = 0; i < 4; i++)
            {
                detector.Record(LinesFor);
            }
        }

        var report = Assert.Single(detector.RecentScopes);
        Assert.Equal(4, report.Commands);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void Commands_outside_a_scope_are_not_counted()
    {
        var detector = new NPlusOneDetector();

        detector.Record(LinesFor);
        using (detector.BeginScope("empty"))
        {
        }

        Assert.Equal(0, Assert.Single(detector.RecentScopes).Commands);
    }

    [Fact]
    public void A_nested_scope_counts_its_own_commands_and_the_outer_one_carries_on()
    {
        var detector = new NPlusOneDetector();

        using (detector.BeginScope("outer"))
        {
            detector.Record("SELECT 1");
            using (detector.BeginScope("inner"))
            {
                detector.Record(LinesFor);
                detector.Record(LinesFor);
            }

            detector.Record("SELECT 2");
        }

        var reports = detector.RecentScopes.ToDictionary(r => r.Name);
        Assert.Equal(2, reports["inner"].Commands);
        Assert.Equal(2, reports["outer"].Commands);
        var outer = Assert.Single(reports["outer"].Shapes);
        Assert.Equal(("SELECT ?", 2), (outer.Shape, outer.Count));
    }

    [Fact]
    public async Task Scopes_on_different_async_flows_do_not_mix()
    {
        var detector = new NPlusOneDetector();

        async Task Run(string name, int commands)
        {
            using var scope = detector.BeginScope(name);
            for (var i = 0; i < commands; i++)
            {
                await Task.Yield();
                detector.Record(LinesFor);
            }
        }

        await Task.WhenAll(Run("a", 3), Run("b", 7), Run("c", 11));

        var counts = detector.RecentScopes.ToDictionary(r => r.Name, r => r.Commands);
        Assert.Equal(new Dictionary<string, int> { ["a"] = 3, ["b"] = 7, ["c"] = 11 }, counts);
    }

    [Fact]
    public void Each_finished_scope_is_reported_once_and_the_oldest_are_dropped()
    {
        var detector = new NPlusOneDetector(new NPlusOneOptions { KeepScopes = 3 });
        var completed = new List<string>();
        detector.ScopeCompleted += report => completed.Add(report.Name);

        for (var i = 1; i <= 5; i++)
        {
            var scope = detector.BeginScope($"scope {i}");
            scope.Dispose();
            scope.Dispose();
        }

        Assert.Equal(["scope 1", "scope 2", "scope 3", "scope 4", "scope 5"], completed);
        Assert.Equal(["scope 3", "scope 4", "scope 5"], detector.RecentScopes.Select(r => r.Name));
    }
}
