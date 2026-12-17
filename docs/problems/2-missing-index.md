# 2. A missing index

**Endpoint:** `GET /customers/by-email?email=...` ([CustomerLookup.cs](../../samples/OrderApi/Problems/CustomerLookup.cs)),
and the fix at `GET /customers/by-email/fixed?email=...`

## What it is

Customers are looked up by email, and nothing indexes `Email`. SQL Server has only the clustered index on `Id`, so it
reads every customer to find one: 100,000 rows on the full seed, for a query that returns one. It's fast enough in
development with a few hundred rows, and gets linearly slower as the table grows. Under load, every one of those scans
competes for the same pages and CPU.

The query asks for `SingleOrDefault`, so SQL Server can't even stop at the first match: it has to read the whole
table to prove there's no second one.

## How it shows up

- **In the plan:** a `Clustered Index Scan` of `PK_Customers` with a predicate on `Email`, where a seek was expected.
  The test `MissingIndexTests` reads the cached plan and asserts exactly that.
- **Not in the plan's own advice.** SQL Server writes a `<MissingIndexes>` hint into many plans, but this query is
  simple enough to get a *trivial* plan (`StatementOptmLevel="TRIVIAL"`), and trivial plans skip the missing-index
  check. The plan scans 100,000 rows and says nothing. The test asserts that too, because it means the clinic can't
  rely on the hint: it has to see a scan of a big table with a predicate on a column no index starts with.
- **In Query Store:** high logical reads per execution (every page of the table) for a query that returns one row.
- **In the clinic's report:** a missing-index finding from the scan itself: 100,000 rows read to keep about 1, a
  predicate on `Email`, and no index on `dbo.Customers` that starts with it. The report says the plan is trivial, which
  is why there's no hint, and suggests `CREATE INDEX IX_Customers_Email ON dbo.Customers (Email)`.
- **Not in `sys.dm_db_missing_index_details` either,** for the same reason: it's fed by the same check.

## The fix

`CREATE UNIQUE INDEX IX_Customers_Email ON dbo.Customers (Email)`, declared in the EF model with
`HasIndex(c => c.Email).IsUnique()`. The scan becomes a seek of two or three pages. Unique because emails are, and
because it tells the optimiser so.

### How the sample shows it

An index is a change to the table, not to the query, so it can't sit behind its own endpoint: put it on
`dbo.Customers` and the broken endpoint is fixed too. The sample keeps the broken table as it is and adds a copy:

- `fixed.Customers` has the same columns and, row for row, the same customers (the seeder copies them on the server
  after the bulk load), plus `IX_Customers_Email`. It's mapped as `IndexedCustomer` in
  [OrderDb.cs](../../samples/OrderApi/Data/OrderDb.cs).
- `/customers/by-email/fixed` runs the same LINQ query against it. The only difference between the two endpoints is
  the index, so the comparison is fair: same rows, same query, same plan shape apart from the seek.
- `dbo.Customers` still has no index on `Email`, and `MissingIndexTests` checks both: the broken lookup scans, the
  fixed one seeks `IX_Customers_Email` and reads a handful of pages, and the two tables hold the same rows.

In a real app there's one table and the fix is the one `CREATE INDEX`, or the `HasIndex` line and a migration.

## Measured

On the full seed, [the benchmark](../benchmark.md) times the endpoint's query against the fix.
The typical call (the median): 14.4 ms before, 1.37 ms after, 11 times faster: 1,357 pages read to 6. What's left is
mostly the round trip and EF Core.
