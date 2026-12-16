# sqlclinic

[![ci](https://github.com/mohsinaliwork686-rgb/sqlclinic/actions/workflows/ci.yml/badge.svg)](https://github.com/mohsinaliwork686-rgb/sqlclinic/actions/workflows/ci.yml)
[![MIT licence](https://img.shields.io/badge/licence-MIT-blue.svg)](LICENSE)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4.svg)

**A SQL Server performance clinic for .NET apps.** A deliberately slow order API with about a million rows and five
planted problems, and the tools that find them: an N+1 detector for EF Core, a Query Store reader, and a report that
explains each finding with evidence.

> **Status: in progress.** Day 3 of 4: the sample app with its five problems and their fixes, the N+1 detector, the
> Query Store reader, and the report that finds all five problems and none of the fixes. The before-and-after
> benchmark and its numbers come next. See the [implementation plan](docs/IMPLEMENTATION_PLAN.md).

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
| 1 | Plan depends on the value | dbo.Orders (@status), query 8 |
| 2 | Missing index | dbo.Customers (Email), query 4 |
| 3 | Large column in a list | dbo.Products (Description), query 14 |
| 4 | Function on a column | dbo.Orders (OrderDate), query 6 |
| 5 | N+1 queries | GET /orders/recent, query 2 |

## 1. The plan depends on the value of @status

**What was seen.** Query 8 ran one plan, compiled for @status = 'OnHold', for 5 runs. It read between 189 and
749,605 pages a run while returning 1 row each time: what it reads depends on the value, not on what comes back. A
plan that suits the value it was compiled for is reused for values it doesn't suit.

**Evidence.**

- Plan 8, compiled for @status = 'OnHold': Index Seek dbo.Orders (IX_Orders_Status), Key Lookup dbo.Orders
  (PK_Orders) for Total. 5 runs, 189 to 749,605 reads (average 159,526), 1 row a run.
- Query Store: query 8, 5 runs, 159,526 logical reads and 95.8 ms a run on average.

**Suggested fix.** Cover the query, so no value needs key lookups: add the columns the key lookup fetches (Total) to
IX_Orders_Status. The seek then suits every value, rare or common. ...

```sql
CREATE INDEX IX_Orders_Status ON dbo.Orders (Status) INCLUDE (Total)
    WITH (DROP_EXISTING = ON);
```
````

And at the end, every query it read, with the fixes among them:

```markdown
- **Query 5**, no finding: 5 runs, 6 reads and 0.10 ms a run, 1 plan; Index Seek fixed.Customers
  (IX_Customers_Email), Key Lookup fixed.Customers (PK_Customers).
  `SELECT TOP(2) [c].[Id], [c].[Name], [c].[E... WHERE [c].[Email] = @email`
- **Query 10**, no finding: 1 run, 1,464 reads and 47.9 ms a run, 1 plan; Clustered Index Scan dbo.Orders (PK_Orders).
  `SELECT TOP(2) COUNT(*) AS [Orders], COALES... WHERE [o].[Status] = 'Delivered' ) AS [o0] GROUP BY [o0].[Key]`
  - SQL Server's plan suggests an index on dbo.Orders (Status) INCLUDE (Total), estimated 88% cheaper.
    IX_Orders_Status already starts with Status, so it's about covering the query.
```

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

## Licence

MIT
