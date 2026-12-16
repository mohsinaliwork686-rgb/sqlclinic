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
- **In Query Store:** logical reads (including LOB reads) out of proportion to the rows returned.

## The fix

Project the columns the response needs:

```csharp
db.Products.Where(p => p.CategoryId == categoryId)
    .OrderBy(p => p.Sku)
    .Select(p => new PriceListItem(p.Sku, p.Name, p.Price))
```

No tracking, no `Description`, and a covering index on `(CategoryId) INCLUDE (Sku, Name, Price)` becomes possible.
