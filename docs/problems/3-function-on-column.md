# 3. A function on a column

**Endpoint:** `GET /reports/monthly-sales?year=2025&month=3` ([MonthlySales.cs](../../samples/OrderApi/Problems/MonthlySales.cs)),
and the fix at `GET /reports/monthly-sales/fixed?year=2025&month=3`

## What it is

The monthly sales report filters with `o.OrderDate.Year == year && o.OrderDate.Month == month`. It reads well in C#,
and EF Core translates it faithfully into `DATEPART(year, [o].[OrderDate]) = @year AND DATEPART(month, [o].[OrderDate]) = @month`.

There's an index on `OrderDate` that includes `Total`, so it has everything the report needs. But an index is sorted
by the column's value, not by `DATEPART` of it, so SQL Server can't seek to March 2025. It reads the whole index and
works out the year and month for every row. The predicate isn't *sargable* (usable as a search argument).

The same happens with `LEFT(Name, 3) = 'abc'`, `ISNULL(Col, 0) = 0`, `Col + 1 = @x`, `UPPER(Email) = @email`, or an
implicit conversion of the column to another type.

## How it shows up

- **In the plan:** an `Index Scan` of `IX_Orders_OrderDate` (every row of the index) with the `DATEPART` predicate,
  where a range would give an `Index Seek`. The test `NonSargableTests` asserts both: the report scans, and the same
  month written as a range seeks into the same index.
- **In Query Store:** logical reads that grow with the size of the table, not the size of the month: 848 pages a run
  on the full seed, where the range reads 27.
- **In the clinic's report:** a finding for `DATEPART` on `dbo.Orders.OrderDate`, read from the function around the
  column in the scan's predicate, with `IX_Orders_OrderDate` named as the index that can't be used, and the range as
  the fix.

## The fix

Filter on a range of the column itself:

```csharp
var from = new DateTime(year, month, 1);
var to = from.AddMonths(1);
db.Orders.Where(o => o.OrderDate >= from && o.OrderDate < to)
```

Half-open (`>=` the first, `<` the next month's first) so the last day's late orders count and nothing counts twice.
That's an `Index Seek` that reads one month of the index.

## Measured

On the full seed, [the benchmark](../benchmark.md) times the endpoint's query against the fix.
For March 2025, the typical call (the median): 70.7 ms before, 3.67 ms after, 19 times faster. 848 pages read to 29, and no `DATEPART` worked out
for 250,000 dates.
