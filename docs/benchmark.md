# The benchmark: each problem before and after its fix

`bench/SqlClinic.Bench` times each planted problem's query against its fix, on the full seed, with
[BenchmarkDotNet](https://benchmarkdotnet.org). This page is the method and the full results; the
[README](../README.md#the-numbers) has the short version.

## Results

On the full seed (100,000 customers, 10,000 products, 250,000 orders, 624,786 order lines), 17 Dec 2026:

| # | Problem | Before | After | Faster | Reads a run, before → after | Allocated, before → after |
| - | ------- | -----: | ----: | -----: | --------------------------- | ------------------------- |
| 1 | N+1 queries | 65.1 ms | 2.56 ms | 25× | about 670 → about 730, in 51 commands → 1 | 1,240 KB → 184 KB |
| 2 | Missing index | 13.9 ms | 1.31 ms | 11× | 1,357 → 6 | 82 KB → 82 KB |
| 3 | Function on a column | 65.4 ms | 3.45 ms | 19× | 848 → 29 | 93 KB → 86 KB |
| 4 | Parameter sniffing | 344 ms | 44.6 ms | 7.7× | 749,605 → 1,464 | 141 KB → 98 KB |
| 5 | Over-fetching | 30.9 ms | 3.92 ms | 7.9× | about 1,700 → about 1,700 | 4,864 KB → 306 KB |

"Before" and "After" are BenchmarkDotNet's means; "Faster" is one over the other. Reads are SQL Server's logical
reads a run for the benchmark's own inputs, from the plan cache after a run (problem 1's before is the orders query,
about 170, plus 50 line queries at about 10 each; a few vary by a page or two from run to run). Allocated is managed memory in the app per call, from
BenchmarkDotNet's memory diagnoser.

What each row says:

1. **N+1 queries.** Both versions read about the same pages. The difference is 51 round trips against 1, and 50
   commands' worth of work in EF Core and the driver. Across a real network, where a round trip costs more than it
   does to a container on the same machine, the gap gets wider.
2. **Missing index.** A scan of 100,000 customers against a seek to one, through `fixed.Customers`, the same rows
   with `IX_Customers_Email` (see the [problem's doc](problems/2-missing-index.md)). The 1.3 ms left is mostly the round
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
- **BenchmarkDotNet's defaults.** Each benchmark in its own process, a pilot stage to choose how many calls make an
  iteration, warm-up iterations, then at least 15 measured ones, more until the error is small, with outliers
  removed. The full table, with error, standard deviation, median and GC counts, is below.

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
dotnet run -c Release --project bench/SqlClinic.Bench  # about five minutes
```

Arguments go to BenchmarkDotNet: `-- --filter '*PriceList*'` runs one problem, `-- --job short` a quicker, rougher
run. Results are written to `BenchmarkDotNet.Artifacts/results` (Markdown, CSV and HTML).

## Full results

```
BenchmarkDotNet v0.15.8, macOS Monterey 12.7.6 (21H1320) [Darwin 21.6.0]
Intel Core i7-4980HQ CPU 2.80GHz (Haswell), 1 CPU, 8 logical and 4 physical cores
.NET SDK 10.0.302
  [Host]     : .NET 10.0.10 (10.0.10, 10.0.1026.32716), X64 RyuJIT x86-64-v3
  DefaultJob : .NET 10.0.10 (10.0.10, 10.0.1026.32716), X64 RyuJIT x86-64-v3
```

| Method               | Categories              | Mean       | Error     | StdDev    | Median     | Ratio | RatioSD | Gen0     | Gen1     | Gen2    | Allocated  | Alloc Ratio |
|--------------------- |------------------------ |-----------:|----------:|----------:|-----------:|------:|--------:|---------:|---------:|--------:|-----------:|------------:|
| RecentOrders         | 1. N+1 queries          |  65.060 ms | 3.3036 ms | 9.1542 ms |  60.584 ms |  1.02 |    0.19 | 333.3333 |        - |       - | 1239.59 KB |        1.00 |
| RecentOrdersFixed    | 1. N+1 queries          |   2.556 ms | 0.0504 ms | 0.0495 ms |   2.557 ms |  0.04 |    0.00 |  54.6875 |        - |       - |  184.11 KB |        0.15 |
|                      |                         |            |           |           |            |       |         |          |          |         |            |             |
| CustomerByEmail      | 2. Missing index        |  13.857 ms | 0.2166 ms | 0.1808 ms |  13.779 ms |  1.00 |    0.02 |  15.6250 |        - |       - |   82.36 KB |        1.00 |
| CustomerByEmailFixed | 2. Missing index        |   1.305 ms | 0.0261 ms | 0.0502 ms |   1.290 ms |  0.09 |    0.00 |  25.3906 |        - |       - |   81.66 KB |        0.99 |
|                      |                         |            |           |           |            |       |         |          |          |         |            |             |
| MonthlySales         | 3. Function on a column |  65.364 ms | 0.3962 ms | 0.3093 ms |  65.224 ms |  1.00 |    0.01 |        - |        - |       - |    92.9 KB |        1.00 |
| MonthlySalesFixed    | 3. Function on a column |   3.449 ms | 0.0677 ms | 0.1168 ms |   3.404 ms |  0.05 |    0.00 |  23.4375 |        - |       - |    85.9 KB |        0.92 |
|                      |                         |            |           |           |            |       |         |          |          |         |            |             |
| StatusStats          | 4. Parameter sniffing   | 343.900 ms | 2.2138 ms | 1.8486 ms | 343.651 ms |  1.00 |    0.01 |        - |        - |       - |  140.95 KB |        1.00 |
| StatusStatsFixed     | 4. Parameter sniffing   |  44.584 ms | 0.3417 ms | 0.2854 ms |  44.502 ms |  0.13 |    0.00 |        - |        - |       - |   97.85 KB |        0.69 |
|                      |                         |            |           |           |            |       |         |          |          |         |            |             |
| PriceList            | 5. Over-fetching        |  30.948 ms | 0.9510 ms | 2.7287 ms |  29.929 ms |  1.01 |    0.12 | 916.6667 | 333.3333 | 83.3333 | 4863.52 KB |        1.00 |
| PriceListFixed       | 5. Over-fetching        |   3.916 ms | 0.0677 ms | 0.0565 ms |   3.897 ms |  0.13 |    0.01 |  93.7500 |   7.8125 |       - |  305.73 KB |        0.06 |

Problem 1's slow benchmark is the noisiest (11 outliers removed, 96 to 176 ms, and a standard deviation of 9 ms):
51 round trips give the timing 51 chances to catch a slow one.
