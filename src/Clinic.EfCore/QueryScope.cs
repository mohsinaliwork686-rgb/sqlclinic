namespace SqlClinic.EfCore;

/// <summary>
/// A unit of work whose commands are counted together: one HTTP request, a background job, or a <c>using</c> block in
/// a test. Scopes flow with async calls. Commands go to the innermost scope open on that flow.
/// </summary>
public sealed class QueryScope : IDisposable
{
    private static readonly AsyncLocal<QueryScope?> CurrentScope = new();

    private readonly NPlusOneDetector _detector;
    private readonly QueryScope? _parent;
    private readonly List<string> _commands = [];
    private readonly Lock _lock = new();
    private ScopeReport? _report;

    internal QueryScope(NPlusOneDetector detector, string name)
    {
        _detector = detector;
        Name = name;
        _parent = CurrentScope.Value;
        CurrentScope.Value = this;
    }

    public string Name { get; }

    internal static QueryScope? Current => CurrentScope.Value;

    internal NPlusOneDetector Detector => _detector;

    internal QueryScope? Parent => _parent;

    /// <summary>The report, once the scope has ended.</summary>
    public ScopeReport? Report => _report;

    internal void Record(string sql)
    {
        lock (_lock)
        {
            if (_report is null)
            {
                _commands.Add(sql);
            }
        }
    }

    /// <summary>What the scope has sent so far, grouped by shape.</summary>
    public ScopeReport Snapshot()
    {
        List<string> commands;
        lock (_lock)
        {
            commands = [.. _commands];
        }

        var shapes = commands
            .GroupBy(SqlShape.Normalise, StringComparer.Ordinal)
            .Select(g => new ShapeCount(g.Key, g.Count(), g.First()))
            .OrderByDescending(s => s.Count)
            .ToList();
        var findings = shapes
            .Where(s => s.Count >= _detector.Options.MinRepeats)
            .Select(s => new NPlusOneFinding(Name, s.Shape, s.Count, s.SampleSql))
            .ToList();
        return new ScopeReport(Name, commands.Count, shapes, findings);
    }

    public void Dispose()
    {
        if (_report is not null)
        {
            return;
        }

        var report = Snapshot();
        lock (_lock)
        {
            _report = report;
        }

        if (CurrentScope.Value == this)
        {
            CurrentScope.Value = _parent;
        }

        _detector.Completed(report);
    }
}
