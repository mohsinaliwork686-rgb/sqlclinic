namespace SqlClinic.QueryStore;

/// <summary>What to rank queries by. Each total is the average per execution times the executions, over every plan.</summary>
public enum QueryStoreRanking
{
    TotalDuration,
    TotalCpu,
    TotalLogicalReads,
}

/// <summary>One query's totals in Query Store. Times are in milliseconds, reads in 8 KB pages.</summary>
public sealed record QueryStoreQuery(
    long QueryId,
    string Text,
    long Executions,
    double TotalDurationMs,
    double TotalCpuMs,
    double TotalLogicalReads,
    int Plans,
    DateTimeOffset LastExecution)
{
    public double AverageDurationMs => Executions == 0 ? 0 : TotalDurationMs / Executions;
    public double AverageLogicalReads => Executions == 0 ? 0 : TotalLogicalReads / Executions;
}

/// <summary>
/// One plan a query has used. Several plans for one query, with very different averages, is the sign of parameter
/// sniffing: which plan ran depended on the values it was compiled for.
/// </summary>
public sealed record QueryStorePlan(
    long PlanId,
    long QueryId,
    long Executions,
    double AverageDurationMs,
    double AverageCpuMs,
    double AverageLogicalReads,
    double MaxDurationMs,
    DateTimeOffset FirstExecution,
    DateTimeOffset LastExecution,
    bool IsForced,
    string PlanXml);
