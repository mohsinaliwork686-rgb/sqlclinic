using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;

using Microsoft.EntityFrameworkCore;

using OrderApi.Data;
using OrderApi.Problems;

namespace SqlClinic.Bench;

/// <summary>
/// Each planted problem's query, as its endpoint runs it, against its fix, on the full seed. Every call makes its own
/// context, as a request does, so both sides pay the same to set one up and take a connection from the pool. The
/// HTTP layer and the N+1 detector are left out: this measures the queries.
/// </summary>
[Config(typeof(KeepSlowCallsConfig))]
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class PlantedProblems
{
    private string connectionString = null!;
    private DbContextOptions<OrderDb> options = null!;
    private string email = null!;

    [GlobalSetup]
    public void Setup() => SetupAsync().GetAwaiter().GetResult();

    /// <summary>
    /// Problem 4's slow case, as after a restart: the plan cache is empty and the rare status comes first, so the plan
    /// is compiled for it (a seek, and a key lookup per row) and every call for the common status reuses it.
    /// </summary>
    [GlobalSetup(Target = nameof(StatusStats))]
    public void SetupBorrowedPlan() => SetupBorrowedPlanAsync().GetAwaiter().GetResult();

    [Benchmark(Baseline = true), BenchmarkCategory("1. N+1 queries")]
    public async Task<List<RecentOrder>> RecentOrders()
    {
        await using var db = new OrderDb(options);
        return await OrderApi.Problems.RecentOrders.SlowAsync(db, Inputs.Take);
    }

    [Benchmark, BenchmarkCategory("1. N+1 queries")]
    public async Task<List<RecentOrder>> RecentOrdersFixed()
    {
        await using var db = new OrderDb(options);
        return await OrderApi.Problems.RecentOrders.FixedAsync(db, Inputs.Take);
    }

    [Benchmark(Baseline = true), BenchmarkCategory("2. Missing index")]
    public async Task<CustomerSummary?> CustomerByEmail()
    {
        await using var db = new OrderDb(options);
        return await CustomerLookup.SlowAsync(db, email);
    }

    [Benchmark, BenchmarkCategory("2. Missing index")]
    public async Task<CustomerSummary?> CustomerByEmailFixed()
    {
        await using var db = new OrderDb(options);
        return await CustomerLookup.FixedAsync(db, email);
    }

    [Benchmark(Baseline = true), BenchmarkCategory("3. Function on a column")]
    public async Task<MonthlySalesTotal> MonthlySales()
    {
        await using var db = new OrderDb(options);
        return await OrderApi.Problems.MonthlySales.SlowAsync(db, Inputs.Year, Inputs.Month);
    }

    [Benchmark, BenchmarkCategory("3. Function on a column")]
    public async Task<MonthlySalesTotal> MonthlySalesFixed()
    {
        await using var db = new OrderDb(options);
        return await OrderApi.Problems.MonthlySales.FixedAsync(db, Inputs.Year, Inputs.Month);
    }

    [Benchmark(Baseline = true), BenchmarkCategory("4. Parameter sniffing")]
    public async Task<StatusTotal> StatusStats()
    {
        await using var db = new OrderDb(options);
        return await OrderApi.Problems.StatusStats.SlowAsync(db, Inputs.CommonStatus);
    }

    [Benchmark, BenchmarkCategory("4. Parameter sniffing")]
    public async Task<StatusTotal> StatusStatsFixed()
    {
        await using var db = new OrderDb(options);
        return await OrderApi.Problems.StatusStats.FixedAsync(db, Inputs.CommonStatus);
    }

    [Benchmark(Baseline = true), BenchmarkCategory("5. Over-fetching")]
    public async Task<List<PriceListItem>> PriceList()
    {
        await using var db = new OrderDb(options);
        return await OrderApi.Problems.PriceList.SlowAsync(db, Inputs.Category);
    }

    [Benchmark, BenchmarkCategory("5. Over-fetching")]
    public async Task<List<PriceListItem>> PriceListFixed()
    {
        await using var db = new OrderDb(options);
        return await OrderApi.Problems.PriceList.FixedAsync(db, Inputs.Category);
    }

    private async Task SetupAsync()
    {
        connectionString = Database.ConnectionString();
        options = Database.Options(connectionString);
        email = await Inputs.EmailAsync(connectionString);
    }

    private async Task SetupBorrowedPlanAsync()
    {
        await SetupAsync();
        await Database.ClearPlanCacheAsync(connectionString);
        await using var db = new OrderDb(options);
        await OrderApi.Problems.StatusStats.SlowAsync(db, Inputs.RareStatus);
    }
}
