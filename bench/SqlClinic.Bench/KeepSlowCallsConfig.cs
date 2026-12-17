using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;

using Perfolizer.Mathematics.OutlierDetection;

namespace SqlClinic.Bench;

/// <summary>
/// BenchmarkDotNet's default job, with every measurement kept. Its default drops the slowest calls as outliers, but a
/// slow call is part of what a user waits for, so here they stay in: the mean, the median and the 95th percentile
/// describe every call that was timed.
/// </summary>
public sealed class KeepSlowCallsConfig : ManualConfig
{
    public KeepSlowCallsConfig()
    {
        AddJob(Job.Default.WithOutlierMode(OutlierMode.DontRemove));
        AddColumn(StatisticColumn.Median, StatisticColumn.P95);
    }
}
