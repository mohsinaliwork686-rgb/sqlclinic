# 2. A missing index

**Endpoint:** `GET /customers/by-email?email=...` ([CustomerLookup.cs](../../samples/OrderApi/Problems/CustomerLookup.cs))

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
- **In the plan's own advice:** SQL Server writes a `<MissingIndexes>` element into the plan XML, with the column it
  wanted and an estimated improvement. The day 3 report reads it.
- **In Query Store:** high logical reads per execution (every page of the table) for a query that returns one row.
- **In `sys.dm_db_missing_index_details`,** after the query has run a few times.

## The fix

`CREATE UNIQUE INDEX IX_Customers_Email ON dbo.Customers (Email)`, declared in the EF model with
`HasIndex(c => c.Email).IsUnique()`. The scan becomes a seek of two or three pages. Unique because emails are, and
because it tells the optimiser so.
