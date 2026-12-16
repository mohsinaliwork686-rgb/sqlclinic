using SqlClinic.QueryStore;

namespace SqlClinic.Report;

public enum FindingKind
{
    /// <summary>The same query, with other values, many times in one request.</summary>
    NPlusOne,

    /// <summary>A scan of a big table to find a few rows, filtering on a column no index starts with.</summary>
    MissingIndex,

    /// <summary>A function or a conversion around a column in a filter, so the filter can't seek.</summary>
    FunctionOnColumn,

    /// <summary>Reads that depend on the value a plan was compiled for, or several plans that cost very differently.</summary>
    ValueDependentPlan,

    /// <summary>A large-value column, such as <c>nvarchar(max)</c>, returned for every row of a list.</summary>
    LargeColumnInList,
}

/// <summary>
/// One thing the report found: what was seen, the evidence for it, and the suggested fix. <see cref="Table"/> and
/// <see cref="Columns"/> say what it's about; <see cref="QueryId"/> and <see cref="Sql"/> say which query.
/// </summary>
public sealed record Finding(
    FindingKind Kind,
    string Title,
    string Seen,
    IReadOnlyList<string> Evidence,
    string Fix)
{
    /// <summary>Code for the fix, in <see cref="FixLanguage"/>, when there's something concrete to show.</summary>
    public string? FixCode { get; init; }

    public string? FixLanguage { get; init; }

    /// <summary>The statement the finding is about, as it was sent.</summary>
    public string? Sql { get; init; }

    public long? QueryId { get; init; }

    /// <summary>For an N+1, the scopes (requests) it was seen in.</summary>
    public IReadOnlyList<string> Scopes { get; init; } = [];

    public TableName? Table { get; init; }

    public IReadOnlyList<string> Columns { get; init; } = [];

    /// <summary>The query's total logical reads in Query Store, which orders the findings: costliest first.</summary>
    public double TotalLogicalReads { get; init; }

    public string KindName => Kind switch
    {
        FindingKind.NPlusOne => "N+1 queries",
        FindingKind.MissingIndex => "Missing index",
        FindingKind.FunctionOnColumn => "Function on a column",
        FindingKind.ValueDependentPlan => "Plan depends on the value",
        FindingKind.LargeColumnInList => "Large column in a list",
        _ => Kind.ToString(),
    };
}

/// <summary>A query the report looked at: its cost in Query Store, what its plans do, and notes that aren't findings.</summary>
public sealed record ExaminedQuery(
    long QueryId,
    string Statement,
    long Executions,
    double AverageLogicalReads,
    double AverageDurationMs,
    int Plans,
    IReadOnlyList<string> Operators,
    IReadOnlyList<string> Notes);

/// <summary>Everything the report found, and everything it looked at to find it.</summary>
public sealed record ClinicReport(
    DateTimeOffset GeneratedAt,
    string Server,
    string Database,
    QueryStoreRanking RankedBy,
    int ScopesWatched,
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<ExaminedQuery> Examined);

/// <summary>Where the report looks, and the thresholds its rules use.</summary>
public sealed class ReportOptions
{
    /// <summary>What Query Store's top queries are ranked by. Logical reads by default: they follow the work, not the load on the machine.</summary>
    public QueryStoreRanking RankBy { get; set; } = QueryStoreRanking.TotalLogicalReads;

    /// <summary>How many of Query Store's top queries to read the plans of. 25 by default.</summary>
    public int TopQueries { get; set; } = 25;

    /// <summary>Only Query Store intervals that ended after this time, when set.</summary>
    public DateTimeOffset? Since { get; set; }

    /// <summary>A table with at least this many rows is big enough for a scan of it to matter. 1,000 by default.</summary>
    public long BigTableRows { get; set; } = 1_000;

    /// <summary>
    /// A scan is looking for a few rows when the plan expects to keep at most this share of the table. 10% by default;
    /// above that, a scan may well be the right plan.
    /// </summary>
    public double FewRowsShare { get; set; } = 0.1;

    /// <summary>Reads that range this many times wider than the rows returned depend on the value. 10 by default.</summary>
    public double ValueDependentRatio { get; set; } = 10;

    /// <summary>The costlier side must read at least this many pages (8 KB each) to be worth a finding. 1,000 by default.</summary>
    public long ValueDependentMinReads { get; set; } = 1_000;

    /// <summary>A query returning at least this many rows a run, on average, is a list. 10 by default.</summary>
    public double ListRows { get; set; } = 10;
}
