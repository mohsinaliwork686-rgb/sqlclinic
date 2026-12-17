# Implementation plan — sqlclinic

> Written before any code. Four days of work, day 1 to day 4. Notes on what changed and why are added at the end of
> each day, in section 13.

## 1. Problem

Most slow .NET apps on SQL Server are slow for the same five or six reasons. An ORM loop that sends one query per row.
A filter on a column nobody indexed. A function wrapped around a column, so the index on it can't be used. A plan
compiled for one rare value and reused for a common one. A `SELECT *` that drags a wide text column across the network
to show three fields.

None of these shows up in a unit test against a few rows. They show up in production, as a page that got slower each
month, and finding the cause means knowing where to look: the commands EF Core sends, the plan SQL Server picked, and
Query Store's history of what ran and how long it took.

`sqlclinic` is two things:

- **A patient.** `samples/OrderApi` is a small order API on SQL Server with about a million rows of seeded data and five
  planted problems, each behind its own endpoint and documented: what it is, how it shows up, and what the fix is.
- **The clinic.** Libraries that find those problems in a running app: an N+1 detector on EF Core's command interceptor,
  a Query Store reader that ranks queries and lists their plans, and a report that puts the findings together with
  evidence. A benchmark shows each fix before and after on the full data.

The point is to show the work a senior .NET engineer does on a slow SQL Server app, with numbers, not just to claim it.

## 2. Non-goals

- **SQL Server only.** No PostgreSQL or MySQL. The ideas carry over, the Query Store queries and plan XML don't.
- **Not an APM product.** No dashboard, no agent, no sampling in production. The clinic runs in tests, in development,
  or against a copy of production data.
- **No automatic fixes.** The clinic finds and explains; a person decides on the index or the rewrite.
- **No stored procedures in the sample.** The sample is an EF Core app, because that's where most of these problems
  come from in .NET code.
- **Nothing from work:** no code, no schemas, no company names. The order domain is generic on purpose.

## 3. The sample: OrderApi

Four tables, sized so the problems are real but the seed still loads in minutes on a laptop:

| Table        | Rows (full seed) | Notes |
| ------------ | ---------------- | ----- |
| `Customers`  | 100,000          | Name, email, country. No index on `Email`. |
| `Products`   | 10,000           | SKU, name, price, category, and a long `Description` (`nvarchar(max)`, 1 to 3 KB of text). |
| `Orders`     | 250,000          | Customer, date, status, total. Status is heavily skewed: about 94% `Delivered`, 50 orders `OnHold`. |
| `OrderLines` | about 650,000    | Order, product, quantity, unit price. |

That's about a million rows. The seeder is deterministic (one seeded `Random`, so the same seed gives the same rows),
writes with `SqlBulkCopy`, and has a small scale for tests with the same shape and the same skew.

Query Store is on for the database, capturing every query, with one-minute intervals so a demo shows up quickly.

### The five planted problems

| # | Problem | Endpoint | How it shows up | The fix |
| - | ------- | -------- | --------------- | ------- |
| 1 | N+1 queries | `GET /orders/recent?take=50` | 1 query for the orders, then 1 per order for its lines: 51 commands | Eager load or project: 1 command |
| 2 | Missing index | `GET /customers/by-email?email=...` | Clustered index scan of every customer to find one | An index on `Email` |
| 3 | Function on a column | `GET /reports/monthly-sales?year=&month=` | `DATEPART` on `OrderDate`, so the index on it is scanned end to end | A date range, which seeks |
| 4 | Parameter sniffing | `GET /orders/stats?status=...` | The plan depends on which status came first: seek and key lookups for a rare status, reused for the common one | Per-value plans for skewed values, or an index that covers the query |
| 5 | Over-fetching | `GET /products/price-list?category=...` | Every product's `Description` crosses the wire to build a list of SKU, name and price | Project the three columns |

Each one is documented in `docs/problems/`, and each has a test that proves it's real against SQL Server: a command
count, a plan operator, a plan that depends on the first value, or bytes received.

## 4. The clinic

### Clinic.EfCore — the N+1 detector

A `DbCommandInterceptor` that records every command EF Core sends, in a scope: one HTTP request (through a small
middleware) or an explicit `using` block. At the end of the scope it groups commands by their **shape**: the SQL with
literals, parameter names and `IN` lists normalised, so `WHERE OrderId = @p0` with 50 different values is one shape
run 50 times. A shape that repeats at least a threshold number of times (default 5) is a finding, with the count, the
shape, a sample of the real SQL, and the scope's name.

It reports to `ILogger` and to a findings sink that tests can read. It doesn't change or block any command.

### Clinic.QueryStore — the Query Store reader

Reads `sys.query_store_query`, `_query_text`, `_plan` and `_runtime_stats`:

- **Top queries**, ranked by total duration, total CPU or total logical reads (each is average times executions, summed
  over plans and intervals), with executions and the number of plans.
- **Plans for a query**, with each plan's executions, average duration and reads, and the plan XML. More than one plan
  for one query is the parameter-sniffing hint the report follows up.

### Clinic.Report (day 3)

Puts the evidence together: Query Store's top queries, their plans read for the operators that matter (scans of big
tables, key lookups, missing-index hints SQL Server writes into the plan, `CONVERT_IMPLICIT` and functions on columns),
plans that vary per query, and the N+1 findings. Writes a Markdown report with one section per finding: what was
seen, the evidence, and the suggested fix.

### bench (day 4)

BenchmarkDotNet against the full seed: each planted problem's endpoint query, before and after its fix, so the README
can say "this went from X ms to Y ms" with the method behind it.

## 5. Decisions

- **SQL Server only for now.** Already decided; see the non-goals.
- **EF Core 10 and minimal APIs.** The detector targets EF Core, so the sample has to be EF Core.
- **One SQL Server container per test run.** Testcontainers starts it once for the run (an assembly fixture), the
  schema and the small seed load once, and tests that read the plan cache or Query Store run one at a time so they
  don't see each other's queries.
- **Tests that need Docker live in their own project.** `SqlClinic.Tests` runs anywhere without Docker;
  `SqlClinic.SqlServerTests` needs Docker. CI runs both on Linux.
- **The schema comes from the EF model** (`EnsureCreated`), with the indexes the problems need declared in it. No
  migrations: the sample database is thrown away and rebuilt, never upgraded.
- **No password in the repo.** The SA password comes from an environment variable, with a local-only default
  documented in `.env.example`. Tests use Testcontainers' own.

## 6. Projects

```
samples/OrderApi                 the slow app: schema, seeder, endpoints
src/Clinic.EfCore                N+1 detector (day 2)
src/Clinic.QueryStore            Query Store reader (day 2)
src/Clinic.Report                findings and the Markdown report (day 3)
bench/SqlClinic.Bench            BenchmarkDotNet, before and after (day 4)
tests/SqlClinic.Tests            no Docker: seeder shape and skew, SQL shapes, report text
tests/SqlClinic.SqlServerTests   Testcontainers: the problems are real, the clinic finds them
```

## 7. Dependencies

- .NET 10, ASP.NET Core minimal APIs, EF Core 10 with `Microsoft.EntityFrameworkCore.SqlServer`.
- `Microsoft.Data.SqlClient` for `SqlBulkCopy` and the Query Store reader.
- xUnit v3 on Microsoft.Testing.Platform, Testcontainers.MsSql, `Microsoft.AspNetCore.Mvc.Testing`.
- BenchmarkDotNet (day 4).
- SQL Server 2022 in Docker (`mcr.microsoft.com/mssql/server:2022-latest`).

## 8. Build order

**Day 1 — the patient.** This plan, the solution skeleton, the OrderApi schema with Query Store on, the seeder, compose
for SQL Server, the five problems behind their endpoints and their docs, a Testcontainers fixture with small skewed
data, a test proving each problem is real, and CI running every test on Linux.

**Day 2 — the detectors.** `Clinic.EfCore` (SQL shapes, the interceptor, scopes, the request middleware) and
`Clinic.QueryStore` (top queries, plans per query). Tests against SQL Server: the detector finds the planted N+1 with
the exact count and doesn't flag the eager-loaded fix; Query Store ranks the slow query first.

**Day 3 — the report.** Plan reading (scans, lookups, missing-index hints, functions on columns), plan variance per
query for parameter sniffing, `Clinic.Report` and a `report` command, and the fixes for problems 2 to 5 behind their own
endpoints, with tests that the report finds each problem and not its fix.

**Day 4 — the numbers.** BenchmarkDotNet before and after on the full seed, the README's results table and a sample
report, and a last pass over the docs.

## 9. Test plan

- **Without Docker:** the seeder's rows are the same for the same seed, the status skew holds, every order has lines,
  and SQL shape normalisation (literals, parameters, `IN` lists, whitespace, comments).
- **With SQL Server:** each problem is real (command counts, plan operators from the plan cache, the plan that depends
  on the first value, bytes received); each endpoint answers; the detector's counts are exact; Query Store ranking
  and plans per query; on day 3, the report finds each problem and none of the fixes.

## 10. Risks

- **Plans on a small seed can differ from plans on the full seed.** The test seed keeps the full seed's skew, and the
  tests assert on operators that follow from the data's shape (a scan where there's no usable index), not on costs.
- **Timing-based assertions are flaky.** Ranking tests use workloads far apart in cost, and logical reads where they
  can; the benchmark, not the tests, measures time.
- **SQL Server in Docker needs about 2 GB of memory** and takes 10 to 20 seconds to start. One container per run keeps
  that cost paid once.
- **Query Store writes asynchronously.** Tests flush it (`sp_query_store_flush_db`) before reading.

## 11. Definition of done

- `docker compose up -d`, seed, run: every problem endpoint answers on the full data.
- Every planted problem has a doc and a test proving it.
- The detector and the reader are tested against real SQL Server; the report finds all five problems and none of
  the fixes.
- The benchmark shows each fix, before and after, and the README has the numbers.
- CI is green on Linux, with every test, including the ones that need Docker.

## 12. Later, maybe

- PostgreSQL (`pg_stat_statements`, `auto_explain`) behind the same report.
- A `dotnet tool` that runs the report against any connection string.
- Wait statistics from Query Store (`sys.query_store_wait_stats`).

## 13. What changed and why

**Day 1.**

- **Seeding is faster than planned.** The plan expected minutes; the full seed is 984,786 rows in 47 seconds on an
  Intel laptop with 16 GB, 42 of them in `SqlBulkCopy` (order lines are 32). Foreign keys are checked as rows
  arrive (`CheckConstraints`), so they stay trusted and the optimiser can use them, and statistics are rebuilt with
  `FULLSCAN` at the end so plans don't depend on when auto-update happens to run.
- **The missing index leaves no hint.** I expected SQL Server's own `<MissingIndexes>` advice in the email lookup's
  plan. A one-table query gets a *trivial* plan, and trivial plans skip that check, so the plan scans 100,000 rows and
  says nothing, and `sys.dm_db_missing_index_details` stays empty too. The test now asserts the silence, and day 3's
  report can't lean on the hint: it has to see a scan of a big table with a predicate on a column no index starts with.
- **Parameter-sensitive plans are off in the sample.** SQL Server 2022 at compatibility level 160 can keep several
  plans for a skewed equality parameter, which would hide problem 4. Most production databases run at a lower level,
  so the sample turns it off and says so in problem 4's doc, and a test checks the setting.
- **Problem 4 is big on the full seed.** One run on the laptop: `Delivered` through `OnHold`'s plan took 909 ms and
  750,023 logical reads; through its own plan, 90 ms and 1,899 reads. Day 4's benchmark measures it properly.
- **Finding a statement in the plan cache needs the plan's database, not the text's.** `sys.dm_exec_sql_text` has no
  database id for prepared statements, which is everything EF Core sends, so the tests filter on
  `sys.dm_exec_plan_attributes` instead. Day 3's plan reader will need the same.
- **Tests that read the plan cache run one at a time.** They share the server's cache, so the SQL Server test project
  turns off parallel tests. The whole suite takes about a minute locally, a third of it starting SQL Server.
- **The API reads its connection string when the first context is made,** not at startup, so the tests'
  `WebApplicationFactory` can point it at the container.

**Day 2.**

- **The N+1 fix came with the detector.** The detector has to be shown not flagging a fix, so problem 1's fix is in
  today, as `/orders/recent/fixed`: a projection of the orders and their lines, one command whatever `take` is. The
  tests also run `Include` (one command) and `Include` with `AsSplitQuery` (two), and none of the three is flagged.
  Fixes for problems 2 to 5 stay on day 3.
- **Shapes are worked out when a scope ends, not per command.** The interceptor only appends the command text to the
  scope's list, so the cost on the hot path is a lock and an append. Reader, scalar and non-query commands all count;
  commands outside any scope (startup, a background loop nobody scoped) are ignored rather than guessed at.
- **Scopes flow with `AsyncLocal`,** so a scope opened in middleware covers everything the request awaits, and
  concurrent requests don't mix; a test runs three scopes at once on interleaved awaits to prove it. Nested scopes
  count to the innermost one.
- **A request's scope is named by method and path,** such as `GET /orders/recent`. That's enough per request, but two
  requests to `/customers/1` and `/customers/2` get different names; grouping findings across requests would want the
  route pattern instead. Left for the report, which will group by shape anyway.
- **The text filter on Query Store escapes `LIKE`'s wildcards.** EF Core's SQL is full of square brackets, and `LIKE`
  reads `[o]` as a character class, so an unescaped `"[o].[Status] = @"` wouldn't match the very text it was copied
  from. The plans-per-query test filters on exactly that text.
- **Totals are averages times counts.** Query Store keeps an average per plan per interval, so the reader multiplies
  back and sums over plans and intervals. The tests check exact execution counts, and that a query run 7 times and
  one run 3 times come back as 7 and 3.
- **Two plans for problem 4, seen in Query Store.** Run `OnHold` then `Delivered`, clear the plan cache, run
  `Delivered` then `OnHold`: Query Store keeps one query with two plans, two executions each, and the plan compiled
  for `OnHold` (with its key lookups) averages more than ten times the reads of the scan. That's the evidence the day
  3 report will use.
- **A plain library needs a newer `System.Security.Cryptography.Pkcs`.** `Microsoft.Data.SqlClient` 6.1 brings
  9.0.11, which has known vulnerabilities, and warnings are errors here. ASP.NET Core apps get a newer one from the
  framework; `Clinic.QueryStore` asks for 10.0.15 itself.
- **Tests:** 29 without Docker, 38 against SQL Server, about 30 seconds for the lot locally, most of it starting the
  container.

**Day 3.**

- **Problem 2's fix reads a copy of the table.** An index is a change to the table, so putting it on
  `dbo.Customers` would fix the broken endpoint too. The seeder copies the customers, on the server, into
  `fixed.Customers` with `IX_Customers_Email`, and `/customers/by-email/fixed` runs the same LINQ query against it:
  same rows, same query, the index the only difference. Problem 2's doc says so; in a real app it's one
  `CREATE INDEX`.
- **Problem 4's fix is a plan per status, not the covering index.** The covering index is the better fix, and the
  report suggests it, but it would change the broken endpoint's plan as well. `/orders/stats/fixed` compares with
  `EF.Constant(status)`, so each of the five statuses is its own query with its own plan, whichever runs first. Fine
  for an enum of five; for free-text values it would flood the plan cache, and the doc says so.
- **The `report` command runs its own workload.** The detector's findings live in the API's process, so a command
  that only read Query Store couldn't see them. `report` empties the sample database's Query Store and plan cache,
  starts the API on a free local port, calls each problem's endpoint and its fix through real HTTP (so each request is
  a detector scope), then reads Query Store and writes the report. The rare status goes first, as after a restart, so
  problem 4 shows the way it does in production. A running API also serves `/clinic/report` on what it has seen.
- **The plan alone isn't enough; the report reads the schema too.** A plan says which index it scanned, not which
  other indexes exist or which columns are `nvarchar(max)`. `DatabaseSchema` reads the user tables, their row counts,
  indexes (keys and includes) and column types, and the rules use both.
- **The rules read shape, not cost.** A missing index is a scan of a table of at least 1,000 rows that expects to keep
  at most 10% of them, filtering on a column no index starts with. A function on a column is a function or
  `CONVERT_IMPLICIT` around a table's column in a scan's predicate; a conversion of a parameter or a count doesn't
  count, and neither does problem 1's fix's `CONVERT` in the select list, which SQL Server only warns may skew an
  estimate. Each threshold is in `ReportOptions`.
- **SQL Server's missing-index hints are findings only for a column no index starts with.** The scan the `Delivered`
  status compiles to, in both the broken and the fixed endpoint, carries a hint for `(Status) INCLUDE (Total)`, and
  the fixed price list one for `(CategoryId) INCLUDE (Sku, Name, Price)`, at 83 to 98%. Both columns already lead an
  index, so the hints are about covering the query: the report lists them as notes under the query, where they're
  true and useful, rather than flag two fixes for a problem they don't have.
- **Key lookups are evidence, not findings.** They're the right plan for a few rows (problem 2's fix does one), so
  the report shows them in operators and uses the columns a lookup fetches to write the covering-index fix for a plan
  that depends on the value.
- **Plan variance needed each plan's range, not just its average.** Run the rare status first and Query Store keeps
  one plan, so "several plans" alone would miss it. The reader now returns each plan's fewest and most reads and
  rows, and the report flags a plan whose reads range ten times wider than its rows (1,000 pages at least), as well as
  plans ten times apart. A scan compiled for `Delivered` reads the same for every status, so on its own it looks like
  any scan; the report sees sniffing once the lookup plan has run or Query Store has kept both. The doc says so.
- **Over-fetching isn't in the reads here.** The descriptions fit in the row, and the slow list and the fix both find
  their products through the category index and a key lookup each, so they read about the same pages: 1,600 and
  1,583 a run on the full seed. The report reads the large column in what the query returns, the rows a run and the
  plan's row size (4,266 bytes against 232), and says it can't see whether the caller shows the column.
- **The seeder rebuilds the indexes after the load.** On the full seed the monthly report scanned `PK_Orders`, not
  `IX_Orders_OrderDate` as its doc says: rows arrive in id order, so the date index filled in random order, split its
  pages and came out at 2,240 pages, 56% full, bigger than the table's 1,899. Rebuilt it's 856, and the scan is of the
  index again (848 reads a run; the range reads 27). It costs about two seconds. Day 1's problem 4 numbers move with
  it: `Delivered` through `OnHold`'s plan read 749,605 pages, through its own 1,464.
- **Plans are fixtures.** The tests without Docker read thirteen plans captured from SQL Server 2022 on the small seed,
  as Query Store kept them: one or two for each problem and each fix, and an implicit conversion.
- **The monthly endpoints check the year as well as the month,** 1900 to 2100, both the broken one and the fix:
  the fix makes a `DateTime` from them, and a year out of range would be a 500 rather than a 400.
- **The report on the full seed** read 15 queries and 38 requests in about five seconds and found the five problems,
  costliest first: the status plan (189 to 749,605 reads), the email scan (1,357 reads to find one customer), the
  price list's descriptions (493 rows, about 2 MB a run), `DATEPART` on the order date, and the N+1 (150 runs of the
  lines query). It flagged none of the fixes.
- **Tests:** 71 without Docker, 57 against SQL Server, about 35 seconds for the lot locally.

**Day 4.**

- **The benchmark times the queries, not the endpoints.** It calls the same static methods the endpoints do, with the
  values the `report` command's workload uses, and makes a `DbContext` per call as a request does. HTTP and the N+1
  detector would add the same cost to both sides and hide the difference, so they're left out.
- **Each pair is checked before it's timed.** The program runs every problem and its fix once on the full seed and
  compares the answers as JSON, so a fix that got faster by answering something else can't get into the table. The
  tests check the same on the small seed. It also refuses to run on anything but the full seed.
- **Problem 4 has its own setup.** Its slow benchmark empties the database's plan cache and runs `OnHold` once, so
  every timed `Delivered` goes through the plan compiled for `OnHold`, as after a restart. The plan cache after the
  run showed that plan, with its key lookup, at 189 reads for `OnHold` and 749,605 for each `Delivered`.
- **Slow calls are kept.** BenchmarkDotNet drops the slowest measurements as outliers by default. The first run did,
  and reported means; but an honest benchmark reports the median and the slow cases, and a slow call is part of what
  a user waits for, so `KeepSlowCallsConfig` keeps every call and adds the 95th percentile. The rerun took ten minutes
  rather than four, because the noise needs more iterations, and its medians are within 10% of the first run's means.
- **Results on the full seed, medians:** N+1 67.7 ms to 2.64 ms (26 times), the missing index 14.4 to 1.37 ms (11),
  `DATEPART` 70.7 to 3.67 ms (19), the borrowed plan 359 to 46.3 ms (7.7), over-fetching 33.4 to 4.02 ms (8.3). Day
  1's problem 4 numbers (909 and 90 ms) were single runs before the index rebuild; these are on warm data.
- **Over-fetching shows in memory, not reads.** Day 3 found both price lists read about the same pages; they still
  differ by eight times in time, and the memory diagnoser says why: 4.9 MB allocated a call against 0.3 MB, the 2 MB
  of descriptions turned into strings nobody reads.
- **The reads in the README are for the benchmark's own inputs,** read from the plan cache after a run, not the
  report's: the report's workload runs three months and three categories, so its reads are averages. For March and
  category 3 they're 29 and about 1,700 pages.
- **N+1 has the widest slow tail for its size.** 51 round trips give the timing 51 chances to catch a slow one: its
  95th percentile is 1.8 times its median, against 1.3 for the fix. Over a real network the gap would grow, because
  each of the 51 commands pays the round trip.
- **The benchmark needs the ASP.NET Core framework.** The sample's types are in a web app, so `SqlClinic.Bench`
  references `Microsoft.AspNetCore.App` to load them.
- **CI builds the benchmark and checks its formatting, but doesn't run it.** It needs the full seed and about five
  minutes, and times on a shared runner wouldn't mean much.
- **The README follows the other projects:** a **Result:** line under the summary and a "What broke" section, from
  the notes above.
- **The sample report is committed** as `docs/sample-report.md`, from the `report` command on the full seed. Query
  Store numbered the queries one higher than in day 3's run, so the README's excerpt now matches the committed file.
