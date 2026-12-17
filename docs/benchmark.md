# The benchmark: each problem before and after its fix

`bench/SqlClinic.Bench` times each planted problem's query against its fix, on the full seed, with
[BenchmarkDotNet](https://benchmarkdotnet.org). This page is the method and the full results; the
[README](../README.md#the-numbers) has the short version.

## Results

On the full seed (100,000 customers, 10,000 products, 250,000 orders, 624,786 order lines), 17 Dec 2026:

| # | Problem | Median, before → after | 95th percentile, before → after | Faster | Commands | Reads a call | Allocated a call |
| - | ------- | ---------------------- | ------------------------------- | -----: | -------- | ------------ | ---------------- |
| 1 | N+1 queries | 67.7 → 2.64 ms | 122 → 3.46 ms | 26× | 51 → 1 | about 670 → about 730 | 1,231 → 184 KB |
| 2 | Missing index | 14.4 → 1.37 ms | 23.5 → 2.23 ms | 11× | 1 → 1 | 1,357 → 6 | 85 → 82 KB |
| 3 | Function on a column | 70.7 → 3.67 ms | 117 → 6.75 ms | 19× | 1 → 1 | 848 → 29 | 93 → 86 KB |
| 4 | Parameter sniffing | 359 → 46.3 ms | 587 → 58.1 ms | 7.7× | 1 → 1 | 749,605 → 1,464 | 141 → 100 KB |
| 5 | Over-fetching | 33.4 → 4.02 ms | 45.3 → 5.54 ms | 8.3× | 1 → 1 | about 1,700 → about 1,700 | 4,865 → 306 KB |

The median is the typical call and the 95th percentile the slow one: one call in twenty took longer. "Faster" is
the median before over the median after. Commands are what EF Core sent for one call. Reads are SQL Server's logical
reads a call for the benchmark's own inputs, from the plan cache after a run (problem 1's before is the orders query,
about 170, plus 50 line queries at about 10 each; a few vary by a page or two from call to call). Allocated is
managed memory in the app a call, from BenchmarkDotNet's memory diagnoser.

What each row says:

1. **N+1 queries.** Both versions read about the same pages. The difference is 51 round trips against 1, and 50
   commands' worth of work in EF Core and the driver. Across a real network, where a round trip costs more than it
   does to a container on the same machine, the gap gets wider.
2. **Missing index.** A scan of 100,000 customers against a seek to one, through `fixed.Customers`, the same rows
   with `IX_Customers_Email` (see the [problem's doc](problems/2-missing-index.md)). The 1.4 ms left is mostly the round
   trip and EF Core.
3. **Function on a column.** Both versions use `IX_Orders_OrderDate`. Through `DATEPART` SQL Server reads all of it
   and works out the year and month of 250,000 dates; through the range it seeks to one month and reads 29 pages.
4. **Parameter sniffing.** `Delivered` (about 94% of orders) through the plan compiled for `OnHold` (one order in
   5,000): a key lookup for every one of about 235,000 rows, against the scan `Delivered` gets with its own plan. The
   fix isn't the best one possible here: a covering index, which the report suggests, would read less than a scan,
   but it would change the slow endpoint's plan too ([why](problems/4-parameter-sniffing.md#which-one-the-sample-uses)).
5. **Over-fetching.** Both read about the same pages, because the descriptions fit in the row and both versions
   find their products through the category index and a key lookup. The time goes on sending 2 MB of
   descriptions for 532 products and turning them into strings that are thrown away: 4.9 MB allocated a call against
   0.3 MB.

## Method

- **What's timed.** The same static methods the endpoints call (`RecentOrders.SlowAsync` and `FixedAsync`, and so
  on), with the values the `report` command's workload uses: the 50 most recent orders, the first customer the
  workload looks up, March 2025, `Delivered`, category 3. Each call makes its own `DbContext`, as a request does, so
  both sides pay the same to set one up and take a connection from the pool. HTTP and the N+1 detector are left out:
  this measures the queries and what EF Core does with their results.
- **The same answer first.** Before timing anything the program runs each problem and its fix once and checks they
  return the same thing, compared as JSON, so each pair is two ways of getting one result. The tests check the same
  on the small seed.
- **Problem 4's plan is set up the way it goes wrong.** Its slow benchmark empties the database's plan cache, as a
  restart would, and runs `OnHold` once, so the plan is compiled for the rare status; every timed call for
  `Delivered` reuses it. After the run the plan cache showed that one plan, with its key lookup, at 189 reads for
  `OnHold` and 749,605 for each `Delivered`.
- **Warm data.** The database fits in SQL Server's memory, and BenchmarkDotNet's warm-up runs every query before
  timing it, so the numbers are CPU, memory and round trips, not disk. That's how a busy app's hot tables behave;
  from cold, the scans would cost more.
- **Every call kept.** BenchmarkDotNet's defaults otherwise: each benchmark in its own process, a pilot stage to
  choose how many calls make an iteration, warm-up iterations, then at least 15 measured ones, more until the error
  is small. Its default also drops the slowest measurements as outliers; a slow call is part of what a user waits
  for, so `KeepSlowCallsConfig` keeps them, and the median and 95th percentile describe every call that was timed.
- **A machine in ordinary use.** The laptop was doing its usual work alongside (a load average of about 5), so the
  slow calls include whatever else it was doing, as a server's would. The medians are steady: an earlier run that
  dropped outliers had means within 10% of them. The full table, with mean, error, standard deviation and GC counts,
  is below.

## The machine

A 2014 MacBook Pro (Intel Core i7-4980HQ, 4 cores, 16 GB), macOS 12. SQL Server 2022 Developer in Docker Desktop
from [compose.yaml](../compose.yaml) (`MSSQL_MEMORY_LIMIT_MB=4096`), the benchmark on the host talking to it over the
forwarded port. .NET 10.0.10, EF Core 10.0.15, Microsoft.Data.SqlClient 6.1.7.

A faster machine gives smaller times. The reads don't change, and the ratios shouldn't move much, except problem 1's,
which grows with the cost of a round trip.

## Run it

```bash
docker compose up -d
dotnet run --project samples/OrderApi -- seed          # the full seed; the benchmark refuses a smaller one
dotnet run -c Release --project bench/SqlClinic.Bench  # five to ten minutes
```

Arguments go to BenchmarkDotNet: `-- --filter '*PriceList*'` runs one problem, `-- --job short` a quicker, rougher
run. Results are written to `BenchmarkDotNet.Artifacts/results` (Markdown, CSV and HTML).

## Full results

```
BenchmarkDotNet v0.15.8, macOS Monterey 12.7.6 (21H1320) [Darwin 21.6.0]
Intel Core i7-4980HQ CPU 2.80GHz (Haswell), 1 CPU, 8 logical and 4 physical cores
.NET SDK 10.0.302
  [Host]     : .NET 10.0.10 (10.0.10, 10.0.1026.32716), X64 RyuJIT x86-64-v3
  Job-AOEBPB : .NET 10.0.10 (10.0.10, 10.0.1026.32716), X64 RyuJIT x86-64-v3

OutlierMode=DontRemove
```
| Method               | Categories              | Mean       | Error      | StdDev      | Median     | P95        | Ratio | RatioSD | Gen0     | Gen1     | Allocated  | Alloc Ratio |
|--------------------- |------------------------ |-----------:|-----------:|------------:|-----------:|-----------:|------:|--------:|---------:|---------:|-----------:|------------:|
| RecentOrders         | 1. N+1 queries          |  79.294 ms | 14.1377 ms |  41.6854 ms |  67.685 ms | 121.665 ms |  1.10 |    0.63 | 333.3333 |        - | 1231.36 KB |        1.00 |
| RecentOrdersFixed    | 1. N+1 queries          |   2.756 ms |  0.1051 ms |   0.3099 ms |   2.643 ms |   3.458 ms |  0.04 |    0.01 |  54.6875 |        - |  184.31 KB |        0.15 |
|                      |                         |            |            |             |            |            |       |         |          |          |            |             |
| CustomerByEmail      | 2. Missing index        |  16.395 ms |  2.0242 ms |   5.9684 ms |  14.405 ms |  23.467 ms |  1.06 |    0.43 |        - |        - |   84.62 KB |        1.00 |
| CustomerByEmailFixed | 2. Missing index        |   1.571 ms |  0.3037 ms |   0.8956 ms |   1.369 ms |   2.234 ms |  0.10 |    0.06 |  23.4375 |        - |   82.04 KB |        0.97 |
|                      |                         |            |            |             |            |            |       |         |          |          |            |             |
| MonthlySales         | 3. Function on a column |  79.931 ms |  6.7718 ms |  19.9669 ms |  70.715 ms | 116.551 ms |  1.04 |    0.32 |        - |        - |   92.92 KB |        1.00 |
| MonthlySalesFixed    | 3. Function on a column |   4.151 ms |  0.3887 ms |   1.1460 ms |   3.671 ms |   6.746 ms |  0.05 |    0.02 |  23.4375 |        - |   86.15 KB |        0.93 |
|                      |                         |            |            |             |            |            |       |         |          |          |            |             |
| StatusStats          | 4. Parameter sniffing   | 397.938 ms | 46.8933 ms | 138.2659 ms | 358.901 ms | 587.342 ms |  1.05 |    0.40 |        - |        - |  140.93 KB |        1.00 |
| StatusStatsFixed     | 4. Parameter sniffing   |  48.057 ms |  1.6435 ms |   4.8459 ms |  46.337 ms |  58.083 ms |  0.13 |    0.02 |        - |        - |   99.55 KB |        0.71 |
|                      |                         |            |            |             |            |            |       |         |          |          |            |             |
| PriceList            | 5. Over-fetching        |  35.133 ms |  1.6801 ms |   4.9539 ms |  33.437 ms |  45.313 ms |  1.02 |    0.19 | 888.8889 | 444.4444 | 4864.97 KB |        1.00 |
| PriceListFixed       | 5. Over-fetching        |   4.295 ms |  0.2134 ms |   0.6293 ms |   4.016 ms |   5.536 ms |  0.12 |    0.02 |  93.7500 |   7.8125 |  305.55 KB |        0.06 |

With every call kept, the standard deviations are wide: a handful of calls took several times the median (problem
4's slowest 1.39 s, problem 1's 336 ms), and they pull the means up. The medians and percentiles are the numbers to
read.
