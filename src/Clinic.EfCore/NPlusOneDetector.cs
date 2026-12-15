using System.Collections.Concurrent;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace SqlClinic.EfCore;

/// <summary>
/// Counts the commands each scope sends, by SQL shape, and reports a shape that repeats. Commands sent outside any
/// scope are not counted. The detector only watches: it never changes or blocks a command.
/// </summary>
public sealed partial class NPlusOneDetector(NPlusOneOptions? options = null, ILogger<NPlusOneDetector>? logger = null)
{
    private readonly ConcurrentQueue<ScopeReport> _recent = new();
    private readonly ILogger _logger = logger ?? NullLogger<NPlusOneDetector>.Instance;

    public NPlusOneOptions Options { get; } = options ?? new NPlusOneOptions();

    /// <summary>Called with each scope's report as it ends.</summary>
    public event Action<ScopeReport>? ScopeCompleted;

    /// <summary>Starts a scope on the current async flow. Dispose it to end it and get its report.</summary>
    public QueryScope BeginScope(string name) => new(this, name);

    /// <summary>The last <see cref="NPlusOneOptions.KeepScopes"/> scopes to end, oldest first.</summary>
    public IReadOnlyList<ScopeReport> RecentScopes => [.. _recent];

    /// <summary>The findings among <see cref="RecentScopes"/>.</summary>
    public IReadOnlyList<NPlusOneFinding> RecentFindings => [.. _recent.SelectMany(r => r.Findings)];

    /// <summary>Records a command against the innermost scope this detector has open, if there is one.</summary>
    internal void Record(string sql)
    {
        var scope = QueryScope.Current;
        while (scope is not null && scope.Detector != this)
        {
            scope = scope.Parent;
        }

        scope?.Record(sql);
    }

    internal void Completed(ScopeReport report)
    {
        _recent.Enqueue(report);
        while (_recent.Count > Options.KeepScopes && _recent.TryDequeue(out _))
        {
        }

        foreach (var finding in report.Findings)
        {
            LogFinding(_logger, finding.Scope, finding.Count, finding.SampleSql);
        }

        ScopeCompleted?.Invoke(report);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "N+1 in {Scope}: the same query ran {Count} times. The first was: {Sql}")]
    private static partial void LogFinding(ILogger logger, string scope, int count, string sql);
}
