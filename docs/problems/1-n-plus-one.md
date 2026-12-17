# 1. N+1 queries

**Endpoint:** `GET /orders/recent?take=50` ([RecentOrders.cs](../../samples/OrderApi/Problems/RecentOrders.cs)),
and the fix at `GET /orders/recent/fixed?take=50`

## What it is

The endpoint loads the 50 most recent orders in one query, then loops over them and loads each order's lines with
`db.Entry(order).Collection(o => o.Lines).LoadAsync()`. That's one query for the list and one more per order: 51
round trips for one page. Each query is fast on its own, which is why this survives code review and every test with
three orders in it. The cost is the round trips: 51 network hops, 51 times through the query pipeline, and a page that
gets slower with every row it shows.

The same shape turns up as lazy loading through proxies, a `foreach` that calls a repository method, or a mapper that
touches a navigation property.

## How it shows up

- **In EF Core's command log:** the same `SELECT ... FROM [OrderLines] WHERE [o].[OrderId] = @p` again and again, once
  per order, with only the parameter changing.
- **In a count:** `take + 1` commands for one request. The test `NPlusOneTests` asserts exactly that.
- **In Query Store:** one cheap query with a very high execution count, and a total duration that's mostly the
  execution count.
- **Not in a plan:** every one of those queries has a perfect index seek. Looking at plans alone won't find it.

## The fix

Load the lines with the orders: `.Include(o => o.Lines)` for one query with a join, or `.AsSplitQuery()` for two
queries with no duplicated order columns, or project straight into the response shape with `.Select(...)`. One or two
round trips whatever `take` is.

The clinic's N+1 detector finds this from the commands themselves: it groups a request's commands by their SQL shape
and flags a shape that repeats. The report adds Query Store's count for that shape, and says the plan is fine: every
one of the commands seeks.

## Measured

On the full seed, [the benchmark](../benchmark.md) times the endpoint's query against the fix.
With `take=50`, the typical call (the median): 67.7 ms before, 2.64 ms after, 26 times faster; one call in twenty
took over 122 ms before, and over 3.46 ms after. Both versions read about the same pages (about 670
and 730); the difference is 51 commands against 1.
