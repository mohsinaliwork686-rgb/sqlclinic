# sqlclinic

[![ci](https://github.com/mohsinaliwork686-rgb/sqlclinic/actions/workflows/ci.yml/badge.svg)](https://github.com/mohsinaliwork686-rgb/sqlclinic/actions/workflows/ci.yml)
[![MIT licence](https://img.shields.io/badge/licence-MIT-blue.svg)](LICENSE)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4.svg)

**A SQL Server performance clinic for .NET apps.** A deliberately slow order API with about a million rows and five
planted problems, and the tools that find them: an N+1 detector for EF Core, a Query Store reader, and a report that
explains each finding with evidence.

> **Status: in progress.** Day 2 of 4: the sample app with its five problems and tests that prove each one is real,
> the N+1 detector and the Query Store reader. The report and the before-and-after numbers come next. See the
> [implementation plan](docs/IMPLEMENTATION_PLAN.md).

## The patient

`samples/OrderApi` is an ASP.NET Core minimal API on EF Core 10 and SQL Server 2022, with customers, products, orders
and order lines. Each problem sits behind its own endpoint and has a doc saying what it is, how it shows up, and what
the fix is:

| # | Problem | Endpoint | Doc |
| - | ------- | -------- | --- |
| 1 | N+1 queries | `GET /orders/recent?take=50` | [1-n-plus-one.md](docs/problems/1-n-plus-one.md) |
| 2 | Missing index | `GET /customers/by-email?email=...` | [2-missing-index.md](docs/problems/2-missing-index.md) |
| 3 | Function on a column | `GET /reports/monthly-sales?year=2025&month=3` | [3-function-on-column.md](docs/problems/3-function-on-column.md) |
| 4 | Parameter sniffing | `GET /orders/stats?status=OnHold` | [4-parameter-sniffing.md](docs/problems/4-parameter-sniffing.md) |
| 5 | Over-fetching | `GET /products/price-list?category=3` | [5-over-fetching.md](docs/problems/5-over-fetching.md) |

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
- `PlansAsync(queryId)`: every plan a query has used, with each plan's executions, averages and XML. Several plans
  with very different reads is the parameter-sniffing sign the report will follow up.

## Run it

You need the .NET 10 SDK and Docker.

```bash
docker compose up -d                                   # SQL Server 2022 as sqlclinic-sql on localhost:1433
dotnet run --project samples/OrderApi -- seed          # about 1M rows, under a minute on a laptop
dotnet run --project samples/OrderApi                  # http://localhost:5290
curl "http://localhost:5290/orders/recent?take=5"   # logs an N+1 warning
curl "http://localhost:5290/clinic/n-plus-one"
```

The SA password defaults to a local-only value in [.env.example](.env.example). To change it, copy that file to `.env`
and edit it; compose and the API both read `SQLCLINIC_SA_PASSWORD`.

`seed --small` loads the test-sized data (about 72,000 rows) in a few seconds.

## Tests

```bash
dotnet test --solution SqlClinic.slnx
```

`tests/SqlClinic.Tests` needs nothing: the seed's shape and skew, SQL shapes, and the detector's counting.
`tests/SqlClinic.SqlServerTests` starts one SQL Server container for the run with Testcontainers, loads the small
seed, and proves each problem is real: the N+1 endpoint sends `take + 1` commands, the email lookup and the monthly
report scan where they should seek, the status query's plan depends on which status came first, and the price list
receives more than ten times the bytes it needs. Then the clinic against them: the detector's exact counts on the
planted N+1 and none on the fixes, and Query Store's ranking and plans per query.

## Licence

MIT
