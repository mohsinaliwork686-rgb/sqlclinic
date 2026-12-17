# 4. Parameter sniffing on skewed data

**Endpoint:** `GET /orders/stats?status=OnHold` and `?status=Delivered` ([StatusStats.cs](../../samples/OrderApi/Problems/StatusStats.cs)),
and the fix at `GET /orders/stats/fixed?status=...`

## What it is

The endpoint counts and sums orders with one status. EF Core sends the status as a parameter, so SQL Server compiles
the query once, for the value it sees first ("sniffs" it), caches the plan and reuses it for every value after.

Usually that's what you want. Here the data is skewed: about 94% of orders are `Delivered` and one in 5,000 is
`OnHold`. There's an index on `Status`, but it doesn't include `Total`.

- Compiled for **`OnHold`**, the plan seeks the status index and does a **key lookup** into the table for each of the
  handful of matching rows. Ideal for a handful.
- Reused for **`Delivered`**, the same plan does a key lookup for each of ~235,000 rows on the full seed: hundreds of
  thousands of random reads where a single scan of the table would have been far cheaper.
- Compiled for **`Delivered`** first, the plan scans the table. Reused for `OnHold`, it scans the whole table to find
  50 rows.

Whichever value comes first after a restart, a deploy or a statistics update decides how fast the endpoint is for
everyone until the plan is next recompiled. That's the classic "it was fine yesterday" problem.

**A note on SQL Server 2022.** Its parameter-sensitive plan optimisation can keep a few plans for one query when a
parameter's values are skewed, which softens exactly this. It only exists at compatibility level 160, and most
production databases run lower. The sample turns it off (`PARAMETER_SENSITIVE_PLAN_OPTIMIZATION = OFF`) so the problem
behaves as it does there; it's also no help when the skew is across ranges rather than equality.

## How it shows up

- **In the plan cache:** one plan for the query, with the execution count of both values. Which plan it is depends on
  which value came first. The test `ParameterSniffingTests` clears the cache, runs `OnHold` then `Delivered` and
  finds a seek with key lookups reused; clears it again, runs `Delivered` first and finds a scan; and checks that
  `Delivered` read far more pages through the borrowed plan than through its own.
- **In Query Store:** more than one plan for the same query over time, with very different average durations or
  reads per plan. Or one plan whose reads range far wider than its rows: on the full seed, compiled for `OnHold`, it
  read 189 pages for `OnHold` and 749,605 for `Delivered`, one row back each time.
- **In the clinic's report:** a finding for either shape of that, with each plan's compiled value, its operators (the
  key lookup and the column it fetches) and its reads. A scan compiled for `Delivered` and reused for `OnHold` reads the
  same for both, so on its own it looks like any other scan: the report sees sniffing once the lookup plan has run, or
  Query Store has kept both plans.

## The fix

It depends on the query, which is why this one needs a person:

- **An index that covers the query** (`Status` including `Total`) makes the lookups disappear, and the seek is right
  for every value. The best fix here.
- **`OPTION (RECOMPILE)`** for a query that runs rarely and whose values vary wildly: a fresh plan per value, at the
  cost of a compile per call.
- **`OPTIMIZE FOR`** a typical value, or separate queries for the known-rare values.
- **Forcing a plan in Query Store** when one plan is good enough for everything and you can't change the code yet.

### Which one the sample uses

`/orders/stats/fixed` uses **per-value plans**. `StatusStats.FixedAsync` compares with `EF.Constant(status)`, so EF
Core writes the status into the SQL as a literal (`WHERE [o].[Status] = 'OnHold'`). Each of the five statuses is its
own query with its own plan, compiled for that value: a seek and a few key lookups for `OnHold`, a scan for
`Delivered`, whichever runs first. Five values means five small plans in the cache. It's safe because the value is an
enum the endpoint has already parsed, never free text; with a column of thousands of values this would flood the plan
cache, and `OPTION (RECOMPILE)` or the index would be the answer.

The covering index is still the better fix here, and it's what the clinic's report suggests: it reads the columns the
key lookup fetches (`Total`) from the plan. But an index on `dbo.Orders` changes the plan of the broken endpoint too,
so the sample can't add it without fixing the problem it's there to show. `ParameterSniffingTests` checks that the
fixed endpoint gets a plan per status in either order, and that it agrees with the slow one for every status.

## Measured

On the full seed, [the benchmark](../benchmark.md) times the endpoint's query against the fix.
`Delivered` through the plan compiled for `OnHold`: 359 ms for the typical call (the median) and 749,605 pages.
Through its own plan, as the fix gives it: 46.3 ms and 1,464 pages, 7.7 times faster. The covering index would read less again; it isn't measured,
for the reason above.
