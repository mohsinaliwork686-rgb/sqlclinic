# sqlclinic

[![ci](https://github.com/mohsinaliwork686-rgb/sqlclinic/actions/workflows/ci.yml/badge.svg)](https://github.com/mohsinaliwork686-rgb/sqlclinic/actions/workflows/ci.yml)
[![MIT licence](https://img.shields.io/badge/licence-MIT-blue.svg)](LICENSE)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4.svg)

**A SQL Server performance clinic for .NET apps.** A deliberately slow order API with about a million rows and five
planted problems, and the tools that find them: an N+1 detector for EF Core, a Query Store reader, and a report that
explains each finding with evidence.

**Result:** on about a million rows, the report finds all five planted problems, each with its evidence, and flags
none of their fixes. Measured with BenchmarkDotNet, each fix makes the typical call 7.7 to 26 times faster: parameter
sniffing from 359 ms to 46 ms, the N+1 from 68 ms to 2.6 ms. [How it was measured](docs/benchmark.md)

> **Status: done.** The sample app with its five problems and their fixes, the N+1 detector, the Query Store reader,
> the report that finds all five problems and none of the fixes, and a benchmark of each fix on the full data. The
> [implementation plan](docs/IMPLEMENTATION_PLAN.md) has how it was built and what changed on the way.

## The patient

`samples/OrderApi` is an ASP.NET Core minimal API on EF Core 10 and SQL Server 2022, with customers, products, orders
and order lines. Each problem sits behind its own endpoint, with its fix next to it at the same path plus `/fixed`,
and has a doc saying what it is, how it shows up, and what the fix is:

| # | Problem | Endpoint | The fix | Doc |
| - | ------- | -------- | ------- | --- |
| 1 | N+1 queries | `GET /orders/recent?take=50` | one projection | [1-n-plus-one.md](docs/problems/1-n-plus-one.md) |
| 2 | Missing index | `GET /customers/by-email?email=...` | the same query on an indexed copy of the table | [2-missing-index.md](docs/problems/2-missing-index.md) |
| 3 | Function on a column | `GET /reports/monthly-sales?year=2025&month=3` | a date range | [3-function-on-column.md](docs/problems/3-function-on-column.md) |
| 4 | Parameter sniffing | `GET /orders/stats?status=OnHold` | a plan per status | [4-parameter-sniffing.md](docs/problems/4-parameter-sniffing.md) |
| 5 | Over-fetching | `GET /products/price-list?category=3` | the three columns it shows | [5-over-fetching.md](docs/problems/5-over-fetching.md) |

An index is a change to the table, not to the query, so problem 2's fix reads `fixed.Customers`: the same rows with
the index on `Email` that `dbo.Customers` lacks. Problem 4's best fix is an index too, so its endpoint uses the other
fix its doc describes. The docs say why.

## The numbers

Each problem's query against its fix, on the full seed, with [BenchmarkDotNet](https://benchmarkdotnet.org)
(`bench/SqlClinic.Bench`):

| # | Problem | Typical call, before → after | Slow call (95th percentile) | Faster | What changed |
| - | ------- | ---------------------------- | --------------------------- | -----: | ------------ |
| 1 | N+1 queries | 67.7 → 2.64 ms | 122 → 3.46 ms | 26× | 51 commands to 1, for about the same pages read |
| 2 | Missing index | 14.4 → 1.37 ms | 23.5 → 2.23 ms | 11× | 1,357 pages read to 6: a seek instead of a scan of 100,000 customers |
| 3 | Function on a column | 70.7 → 3.67 ms | 117 → 6.75 ms | 19× | 848 pages to 29: one month of the date index instead of all of it |
| 4 | Parameter sniffing | 359 → 46.3 ms | 587 → 58.1 ms | 7.7× | `Delivered` through the plan compiled for `OnHold`: 749,605 pages to 1,464 |
| 5 | Over-fetching | 33.4 → 4.02 ms | 45.3 → 5.54 ms | 8.3× | about the same pages, but 2 MB of descriptions not sent: 4.9 MB allocated a call to 0.3 MB |

The typical call is the median, and "Faster" compares medians. Every call is kept, slow ones included, and every
pair is checked to give the same answer before it's timed. Each call makes its own `DbContext`, as a request does,
and the data is warm, so the times are CPU, memory and round trips rather than disk. Measured on a 2014 MacBook
Pro with SQL Server 2022 in Docker; a faster machine gives smaller times, but the pages read are the same anywhere.
[docs/benchmark.md](docs/benchmark.md) has the method, the machine and BenchmarkDotNet's full table.

## The clinic

### N+1 detector (`src/Clinic.EfCore`)

An EF Core `DbCommandInterceptor` that counts the commands each scope sends (one HTTP request, or a `using` block)
and groups them by SQL shape: literals, parameter names and `IN` lists normalised, so the same query with 50
different ids is one shape run 50 times. A shape that runs at least 5 times in one scope is a finding, logged as a
warning with the count and the first command. It only watches; it never changes or blocks a command.

```csharp
builder.Services.AddNPlusOneDetector();
builder.Services.AddDbContext<OrderDb>((services, options) => options
    .UseSqlServer(connectionString)
    .UseNPlusOneDetector(services));

app.UseNPlusOneDetector();   // one scope per request
```

On the sample, `GET /orders/recent?take=10` is flagged with 11 commands, 10 of one shape; `GET /orders/recent/fixed`
sends 1 and isn't. Recent findings are at `GET /clinic/n-plus-one`. In a test or a job, open a scope yourself:

```csharp
using (detector.BeginScope("nightly export")) { ... }
```

### Query Store reader (`src/Clinic.QueryStore`)

Reads `sys.query_store_*` in the database the connection string names:

- `TopQueriesAsync(rankBy)`: the queries that cost the most by total duration, CPU or logical reads (average times
  executions, over every plan and interval), with their execution and plan counts.
- `PlansAsync(queryId)`: every plan a query has used, with each plan's executions, averages, fewest and most reads,
  rows, and XML.

### Report (`src/Clinic.Report`)

Reads the plans of Query Store's top queries, puts them together with the N+1 detector's scopes, and writes Markdown
with one section per finding: what was seen, the evidence, and a suggested fix. Each rule reads something that follows
from the data's shape, not a cost estimate:

| Finding | What the report reads |
| ------- | --------------------- |
| N+1 queries | the detector's repeated shape, and Query Store's count for it |
| Missing index | a scan of a big table that keeps a few rows, filtering on a column no index starts with; or SQL Server's own missing-index hint for such a column |
| Function on a column | a function or `CONVERT_IMPLICIT` around a column in a scan's predicate |
| Plan depends on the value | one plan whose reads range far wider than its rows, or several plans far apart in reads, with the values each was compiled for |
| Large column in a list | an `nvarchar(max)` (or other large-value) column in what a query returns, for many rows a run |

SQL Server's hints for a column that already leads an index are about covering a query; the report lists them as
notes on the query, not as findings. Key lookups are evidence, not findings: they're the right plan for a few rows.

```csharp
var report = await new ClinicReporter(connectionString).BuildAsync(detector.RecentScopes);
File.WriteAllText("report.md", MarkdownReport.Write(report));
```

On the full seed, after the `report` command's workload, it finds the five planted problems and none of the fixes.
The start of what it writes:

````markdown
**5 findings**, costliest first:

| # | Finding | About |
| - | ------- | ----- |
| 1 | Plan depends on the value | dbo.Orders (@status), query 9 |
| 2 | Missing index | dbo.Customers (Email), query 5 |
| 3 | Large column in a list | dbo.Products (Description), query 15 |
| 4 | Function on a column | dbo.Orders (OrderDate), query 7 |
| 5 | N+1 queries | GET /orders/recent, query 2 |

## 1. The plan depends on the value of @status

**What was seen.** Query 9 ran one plan, compiled for @status = 'OnHold', for 5 runs. It read between 189 and
749,605 pages a run while returning 1 row each time: what it reads depends on the value, not on what comes back. A
plan that suits the value it was compiled for is reused for values it doesn't suit.

**Evidence.**

- Plan 9, compiled for @status = 'OnHold': Index Seek dbo.Orders (IX_Orders_Status), Key Lookup dbo.Orders
  (PK_Orders) for Total. 5 runs, 189 to 749,605 reads (average 159,526), 1 row a run.
- Query Store: query 9, 5 runs, 159,526 logical reads and 107.1 ms a run on average.

**Suggested fix.** Cover the query, so no value needs key lookups: add the columns the key lookup fetches (Total) to
IX_Orders_Status. The seek then suits every value, rare or common. ...

```sql
CREATE INDEX IX_Orders_Status ON dbo.Orders (Status) INCLUDE (Total)
    WITH (DROP_EXISTING = ON);
```
````

And at the end, every query it read, with the fixes among them:

```markdown
- **Query 6**, no finding: 5 runs, 6 reads and 0.11 ms a run, 1 plan; Index Seek fixed.Customers
  (IX_Customers_Email), Key Lookup fixed.Customers (PK_Customers).
  `SELECT TOP(2) [c].[Id], [c].[Name], [c].[E... WHERE [c].[Email] = @email`
- **Query 11**, no finding: 1 run, 1,464 reads and 60.7 ms a run, 1 plan; Clustered Index Scan dbo.Orders (PK_Orders).
  `SELECT TOP(2) COUNT(*) AS [Orders], COALES... WHERE [o].[Status] = 'Delivered' ) AS [o0] GROUP BY [o0].[Key]`
  - SQL Server's plan suggests an index on dbo.Orders (Status) INCLUDE (Total), estimated 88% cheaper.
    IX_Orders_Status already starts with Status, so it's about covering the query.
```

The whole report from that run is in [docs/sample-report.md](docs/sample-report.md).

## What broke

- **The missing index left no hint.** SQL Server adds a missing-index hint to a plan that needs one, and the report
  was going to read it. But the email lookup's plan is trivial, and SQL Server skips that check for trivial plans, so
  there was no hint to read. The report now reads the scan itself: a big table, a filter on a column no index starts
  with, and a few rows kept. A test runs that rule on a captured plan that has no hint.
- **The date index came out bigger than the table.** Run on the full seed, the monthly sales query scanned
  `PK_Orders`, not `IX_Orders_OrderDate` as its doc said. The bulk load had filled the date index in random order and
  left it 56% full: 2,240 pages, more than the table's 1,899. The seeder now rebuilds the indexes after loading (856
  pages), and the tests check that the scan is of the date index.
- **Parameter sniffing hid from the first rule.** Run the rare status first, as after a restart, and Query Store
  keeps one plan, so a rule that looked for several plans per query found nothing. The reader now returns each
  plan's fewest and most reads, and the report flags a plan whose reads range ten times wider than its rows: 189 to
  749,605 pages, for one row each time, on the full seed.
- **Over-fetching didn't show in the reads.** The slow price list and its fix read about the same pages, so a rule
  on reads, or a benchmark that only counted them, would call them equal. The report reads the large column in what
  a query returns, and the benchmark's memory column shows the cost: 4.9 MB allocated a call against 0.3 MB.

## Run it

You need the .NET 10 SDK and Docker.

```bash
docker compose up -d                                   # SQL Server 2022 as sqlclinic-sql on localhost:1433
dotnet run --project samples/OrderApi -- seed          # about 1M rows, under a minute on a laptop
dotnet run --project samples/OrderApi -- report        # every endpoint and its fix, then the report
```

`report` empties the sample database's Query Store and plan cache (so the report shows only this run, and problem 4's
plan is compiled for the value sent first), starts the API on a free local port, calls each problem's endpoint and its
fix 3 to 5 times, and writes `sqlclinic-report.md`. `dotnet run` runs it from `samples/OrderApi`, so that's where the
file goes unless `--out` says otherwise; the command prints the full path and the findings' titles. It takes a few
seconds.

To use the API yourself and get a report on what you did:

```bash
dotnet run --project samples/OrderApi                  # http://localhost:5290
curl "http://localhost:5290/orders/recent?take=5"      # logs an N+1 warning
curl "http://localhost:5290/clinic/n-plus-one"
curl "http://localhost:5290/clinic/report"             # the report, as Markdown, on Query Store as it stands
```

The SA password defaults to a local-only value in [.env.example](.env.example). To change it, copy that file to `.env`
and edit it; compose and the API both read `SQLCLINIC_SA_PASSWORD`.

`seed --small` loads the test-sized data (about 72,000 rows) in a few seconds.

To time each problem against its fix, on the full seed (five to ten minutes):

```bash
dotnet run -c Release --project bench/SqlClinic.Bench
```

## Tests

```bash
dotnet test --solution SqlClinic.slnx
```

`tests/SqlClinic.Tests` needs nothing: the seed's shape and skew, SQL shapes, the detector's counting, and the
report's rules, order and text on plans captured from SQL Server 2022 (in `tests/SqlClinic.Tests/Plans`).
`tests/SqlClinic.SqlServerTests` starts one SQL Server container for the run with Testcontainers, loads the small
seed, and proves each problem is real: the N+1 endpoint sends `take + 1` commands, the email lookup and the monthly
report scan where they should seek, the status query's plan depends on which status came first, and the price list
receives more than ten times the bytes it needs. Each fix is shown to do what its doc says and to answer the same.
Then the clinic against them: the detector's exact counts, Query Store's ranking and plans per query, and the report
on the `report` command's workload, which finds each of the five problems once and flags none of the fixes.

The tests prove what each problem and fix do, not how long they take: a timing assertion fails whenever the machine
is busy, so time is the benchmark's job.

## Licence

MIT
