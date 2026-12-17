# 5. Over-fetching columns

**Endpoint:** `GET /products/price-list?category=3` ([PriceList.cs](../../samples/OrderApi/Problems/PriceList.cs)),
and the fix at `GET /products/price-list/fixed?category=3`

## What it is

The price list needs three columns: SKU, name and price. The code loads whole `Product` entities and maps them
afterwards, so EF Core selects every column, including `Description`, an `nvarchar(max)` of 1 to 3 KB per product.
For one category on the full seed that's about 500 products and a megabyte or two of text read from disk, sent over the
network, materialised into strings and thrown away, to build a response of about 30 KB.

Wide columns also change the plan: SQL Server can't answer from a narrow index, and large values may live off-row, so
each one costs extra reads.

## How it shows up

- **In the SQL:** `SELECT [p].[Id], [p].[CategoryId], [p].[Description], ...` for an endpoint that returns three
  fields.
- **In bytes received:** `SqlConnection` statistics show the price list's query receiving many times the bytes of a
  query for just the three columns. The test `OverFetchingTests` asserts at least ten times.
- **Not in Query Store's reads, here.** The descriptions fit in the row, and both the slow list and the fix find their
  products through the category index and a key lookup per product, so they read about the same pages (1,600 and 1,583
  a run on the full seed). The difference is in what's sent, and in the plan's estimated row size: 4,266 bytes against
  232.
- **In the clinic's report:** a finding for a large-value column (`Description`, `nvarchar(max)`) in what a query
  returns, for a list of about 500 rows a run. The report can't see the caller, so it says so: if the list does show
  the column, it isn't a problem.

## The fix

Project the columns the response needs:

```csharp
db.Products.Where(p => p.CategoryId == categoryId)
    .OrderBy(p => p.Sku)
    .Select(p => new PriceListItem(p.Sku, p.Name, p.Price))
```

No tracking, no `Description`, and a covering index on `(CategoryId) INCLUDE (Sku, Name, Price)` becomes possible.
SQL Server suggests that index in the fix's plan, and the report lists it as a note: the fix still does a key lookup per
product, and the index would remove them.

## Measured

On the full seed, [the benchmark](../benchmark.md) times the endpoint's query against the fix.
Category 3, 532 products, the typical call (the median): 33.4 ms before, 4.02 ms after, 8.3 times faster, for about the same pages read (about
1,700). The slow version allocates 4.9 MB a call against 0.3 MB: 2 MB of descriptions sent and turned into strings
nobody reads.
