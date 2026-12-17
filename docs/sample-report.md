# sqlclinic report

`Orders` on `localhost,1433`, 2026-12-17 07:05 UTC. The report read the plans of the top 15 queries in Query Store by total logical reads, and 38 scopes from the N+1 detector.

**5 findings**, costliest first:

| # | Finding | About |
| - | ------- | ----- |
| 1 | Plan depends on the value | dbo.Orders (@status), query 9 |
| 2 | Missing index | dbo.Customers (Email), query 5 |
| 3 | Large column in a list | dbo.Products (Description), query 15 |
| 4 | Function on a column | dbo.Orders (OrderDate), query 7 |
| 5 | N+1 queries | GET /orders/recent, query 2 |

## 1. The plan depends on the value of @status

**What was seen.** Query 9 ran one plan, compiled for @status = 'OnHold', for 5 runs. It read between 189 and 749,605 pages a run while returning 1 row each time: what it reads depends on the value, not on what comes back. A plan that suits the value it was compiled for is reused for values it doesn't suit.

**Evidence.**

- Plan 9, compiled for @status = 'OnHold': Index Seek dbo.Orders (IX_Orders_Status), Key Lookup dbo.Orders (PK_Orders) for Total. 5 runs, 189 to 749,605 reads (average 159,526), 1 row a run.
- Query Store: query 9, 5 runs, 159,526 logical reads and 107.1 ms a run on average.

```sql
SELECT TOP(2) COUNT(*) AS [Orders], COALESCE(SUM([o0].[Total]), 0.0) AS [Total]
FROM (
    SELECT [o].[Total], 1 AS [Key]
    FROM [Orders] AS [o]
    WHERE [o].[Status] = @status
) AS [o0]
GROUP BY [o0].[Key]
```

**Suggested fix.** Cover the query, so no value needs key lookups: add the columns the key lookup fetches (Total) to IX_Orders_Status. The seek then suits every value, rare or common. If the index can't change, give each value its own plan (a literal for a handful of known values, `OPTION (RECOMPILE)` for a query that runs rarely), or force the plan that's good enough for every value in Query Store.

```sql
CREATE INDEX IX_Orders_Status ON dbo.Orders (Status) INCLUDE (Total)
    WITH (DROP_EXISTING = ON);
```

## 2. Missing index on dbo.Customers (Email)

**What was seen.** Every run scans dbo.Customers: a Clustered Index Scan of PK_Customers reads all 100,000 rows to keep about 1, filtering on Email. No index on dbo.Customers starts with Email, so there's nothing to seek on.

**Evidence.**

- Plan: Clustered Index Scan dbo.Customers (PK_Customers) with the predicate `[c].[Email]=[@email]`, an estimated 1 of 100,000 rows kept.
- The plan is trivial (`StatementOptmLevel="TRIVIAL"`). SQL Server skips its missing-index check for trivial plans, so the plan has no hint of its own: the scan and its predicate are the evidence.
- Query Store: query 5, 5 runs, 1,357 logical reads and 17.0 ms a run on average.
- Indexes on dbo.Customers: PK_Customers (Id). None starts with Email.

```sql
SELECT TOP(2) [c].[Id], [c].[Name], [c].[Email], [c].[Country]
FROM [Customers] AS [c]
WHERE [c].[Email] = @email
```

**Suggested fix.** Index Email on dbo.Customers, so the query seeks to the rows it wants. If the values are unique, make the index unique too: it tells the optimiser at most one row can match. In EF Core that's a `HasIndex` in the model and a migration.

```sql
CREATE INDEX IX_Customers_Email ON dbo.Customers (Email);
```

## 3. Large column in a list: dbo.Products.Description

**What was seen.** Each run returns about 493 rows, each with Description (nvarchar(max)). The plan estimates 4,266 bytes a row, about 2,054 KB a run. A list rarely shows a long column; if this one doesn't, every run reads it, sends it and throws it away.

**Evidence.**

- Selects 6 of the 6 columns of dbo.Products: Id, Sku, Name, CategoryId, Price, Description.
- Plan: Index Seek dbo.Products (IX_Products_CategoryId), Key Lookup dbo.Products (PK_Products) for Sku, Name, Price, Description.
- Query Store: query 15, 3 runs, 1,600 logical reads and 44.1 ms a run on average. 493 rows a run.

```sql
SELECT [p].[Id], [p].[CategoryId], [p].[Description], [p].[Name], [p].[Price], [p].[Sku]
FROM [Products] AS [p]
WHERE [p].[CategoryId] = @categoryId
ORDER BY [p].[Sku]
```

**Suggested fix.** Select only the columns the caller shows, with a projection, and load the long column only where one row needs it. The report can't see the caller: if the list does show it, this isn't a problem.

```csharp
.Select(x => new { x.Id, x.Sku, x.Name, x.CategoryId, x.Price })
```

## 4. DATEPART on dbo.Orders.OrderDate stops a seek

**What was seen.** The filter wraps OrderDate in DATEPART, so SQL Server can't seek on it: it reads all 250,000 rows of IX_Orders_OrderDate and works out DATEPART for each one. IX_Orders_OrderDate starts with OrderDate, but an index is sorted by the column's values, not by DATEPART of them.

**Evidence.**

- Plan: Index Scan dbo.Orders (IX_Orders_OrderDate) with the predicate `datepart(year,[o].[OrderDate])=[@year] AND datepart(month,[o].[OrderDate])=[@month]`, every row read to keep an estimated 10,667.
- Query Store: query 7, 3 runs, 848 logical reads and 93.2 ms a run on average.

```sql
SELECT TOP(2) COUNT(*) AS [Orders], COALESCE(SUM([o0].[Total]), 0.0) AS [Total]
FROM (
    SELECT [o].[Total], 1 AS [Key]
    FROM [Orders] AS [o]
    WHERE DATEPART(year, [o].[OrderDate]) = @year AND DATEPART(month, [o].[OrderDate]) = @month
) AS [o0]
GROUP BY [o0].[Key]
```

**Suggested fix.** Compare OrderDate itself with a half-open range: from the first moment of the period up to, but not including, the first moment of the next. That seeks into IX_Orders_OrderDate and reads only the period, and the last day's late rows still count.

```csharp
var from = new DateTime(year, month, 1);
var to = from.AddMonths(1);
query.Where(x => x.OrderDate >= from && x.OrderDate < to)
```

## 5. N+1 queries in GET /orders/recent

**What was seen.** GET /orders/recent sent the same query 50 times in one scope, with only its parameters changing. Each one is cheap; together they're a round trip per row where one or two would do.

**Evidence.**

- N+1 detector: 3 of 3 scopes for GET /orders/recent had it, 51 commands each, 50 of them this one.
- Query Store: query 2 ran 150 times, 11 logical reads and 0.08 ms each: cheap alone, costly in number.
- Its plan isn't the problem: every run seeks (Index Seek dbo.OrderLines (IX_OrderLines_OrderId), Key Lookup dbo.OrderLines (PK_OrderLines)). The count is, and only the commands show it.

```sql
SELECT [o].[Id], [o].[OrderId], [o].[ProductId], [o].[Quantity], [o].[UnitPrice]
FROM [OrderLines] AS [o]
WHERE [o].[OrderId] = @p
```

**Suggested fix.** Load the rows with the query that found their parents: `.Include(...)` for one query with a join, `.AsSplitQuery()` for two, or a projection with `.Select(...)` straight into the response. Or collect the keys and load the rows in one query with `WHERE ... IN (...)`.

```csharp
var parents = await query.Include(p => p.Children).ToListAsync();                  // one round trip
var parents = await query.Include(p => p.Children).AsSplitQuery().ToListAsync();   // two
```

## Looked at

Every query the report read the plans of, in Query Store's order, and what each one's plans do.

- **Query 9**, finding 1: 5 runs, 159,526 reads and 107.1 ms a run, 1 plan; Index Seek dbo.Orders (IX_Orders_Status), Key Lookup dbo.Orders (PK_Orders).
  `SELECT TOP(2) COUNT(*) AS [Orders], COALES... WHERE [o].[Status] = @status ) AS [o0] GROUP BY [o0].[Key]`
- **Query 5**, finding 2: 5 runs, 1,357 reads and 17.0 ms a run, 1 plan; Clustered Index Scan dbo.Customers (PK_Customers).
  `SELECT TOP(2) [c].[Id], [c].[Name], [c].[E... WHERE [c].[Email] = @email`
- **Query 15**, finding 3: 3 runs, 1,600 reads and 44.1 ms a run, 1 plan; Index Seek dbo.Products (IX_Products_CategoryId), Key Lookup dbo.Products (PK_Products).
  `SELECT [p].[Id], [p].[CategoryId], [p].[De... WHERE [p].[CategoryId] = @categoryId ORDER BY [p].[Sku]`
- **Query 16**, no finding: 3 runs, 1,583 reads and 2.81 ms a run, 1 plan; Index Seek dbo.Products (IX_Products_CategoryId), Key Lookup dbo.Products (PK_Products).
  `SELECT [p].[Sku], [p].[Name], [p].[Price]... WHERE [p].[CategoryId] = @categoryId ORDER BY [p].[Sku]`
- **Query 7**, finding 4: 3 runs, 848 reads and 93.2 ms a run, 1 plan; Index Scan dbo.Orders (IX_Orders_OrderDate).
  `SELECT TOP(2) COUNT(*) AS [Orders], COALES... WHERE DATEPART(year, [o].[OrderDate]) = @year AND DATEPART(mo...`
- **Query 4**, no finding: 3 runs, 732 reads and 1.73 ms a run, 1 plan; Index Scan dbo.Orders (IX_Orders_OrderDate), Key Lookup dbo.Orders (PK_Orders), Index Seek dbo.OrderLines (IX_OrderLines_OrderId), Key Lookup dbo.OrderLines (PK_OrderLines).
  `SELECT [o1].[Id], [o1].[OrderDate], [o1].[c], [o1].[Total], [o0].[ProductId], [o0].[Quantity], [o0].[UnitPr...`
- **Query 2**, finding 5: 150 runs, 11 reads and 0.08 ms a run, 1 plan; Index Seek dbo.OrderLines (IX_OrderLines_OrderId), Key Lookup dbo.OrderLines (PK_OrderLines).
  `SELECT [o].[Id], [o].[OrderId], [o].[Produ... WHERE [o].[OrderId] = @p`
- **Query 11**, no finding: 1 run, 1,464 reads and 60.7 ms a run, 1 plan; Clustered Index Scan dbo.Orders (PK_Orders).
  `SELECT TOP(2) COUNT(*) AS [Orders], COALES... WHERE [o].[Status] = 'Delivered' ) AS [o0] GROUP BY [o0].[Key]`
  - SQL Server's plan suggests an index on dbo.Orders (Status) INCLUDE (Total), estimated 88% cheaper. IX_Orders_Status already starts with Status, so it's about covering the query.
- **Query 12**, no finding: 1 run, 1,464 reads and 35.2 ms a run, 1 plan; Clustered Index Scan dbo.Orders (PK_Orders).
  `SELECT TOP(2) COUNT(*) AS [Orders], COALES... WHERE [o].[Status] = 'Shipped' ) AS [o0] GROUP BY [o0].[Key]`
  - SQL Server's plan suggests an index on dbo.Orders (Status) INCLUDE (Total), estimated 89% cheaper. IX_Orders_Status already starts with Status, so it's about covering the query.
- **Query 13**, no finding: 1 run, 1,464 reads and 34.4 ms a run, 1 plan; Clustered Index Scan dbo.Orders (PK_Orders).
  `SELECT TOP(2) COUNT(*) AS [Orders], COALES... WHERE [o].[Status] = 'Pending' ) AS [o0] GROUP BY [o0].[Key]`
  - SQL Server's plan suggests an index on dbo.Orders (Status) INCLUDE (Total), estimated 89% cheaper. IX_Orders_Status already starts with Status, so it's about covering the query.
- **Query 14**, no finding: 1 run, 1,464 reads and 34.5 ms a run, 1 plan; Clustered Index Scan dbo.Orders (PK_Orders).
  `SELECT TOP(2) COUNT(*) AS [Orders], COALES... WHERE [o].[Status] = 'Cancelled' ) AS [o0] GROUP BY [o0].[Key]`
  - SQL Server's plan suggests an index on dbo.Orders (Status) INCLUDE (Total), estimated 89% cheaper. IX_Orders_Status already starts with Status, so it's about covering the query.
- **Query 1**, no finding: 3 runs, 171 reads and 0.40 ms a run, 1 plan; Index Scan dbo.Orders (IX_Orders_OrderDate), Key Lookup dbo.Orders (PK_Orders).
  `SELECT TOP(@p) [o].[Id], [o].[CustomerId], [o].[OrderDate], [o].[Status], [o].[Total] FROM [Orders] AS [o]...`
- **Query 10**, no finding: 1 run, 189 reads and 0.33 ms a run, 1 plan; Index Seek dbo.Orders (IX_Orders_Status), Key Lookup dbo.Orders (PK_Orders).
  `SELECT TOP(2) COUNT(*) AS [Orders], COALES... WHERE [o].[Status] = 'OnHold' ) AS [o0] GROUP BY [o0].[Key]`
- **Query 8**, no finding: 3 runs, 27 reads and 2.97 ms a run, 1 plan; Index Seek dbo.Orders (IX_Orders_OrderDate).
  `SELECT TOP(2) COUNT(*) AS [Orders], COALES... WHERE [o].[OrderDate] >= @from AND [o].[OrderDate] < @to ) AS...`
- **Query 6**, no finding: 5 runs, 6 reads and 0.11 ms a run, 1 plan; Index Seek fixed.Customers (IX_Customers_Email), Key Lookup fixed.Customers (PK_Customers).
  `SELECT TOP(2) [c].[Id], [c].[Name], [c].[E... WHERE [c].[Email] = @email`
