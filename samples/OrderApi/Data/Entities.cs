namespace OrderApi.Data;

public sealed class Customer
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public required string Email { get; set; }
    public required string Country { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<Order> Orders { get; } = [];
}

/// <summary>
/// Problem 2's fix: the same customers, row for row, in <c>fixed.Customers</c>, with the index on <c>Email</c> that
/// <c>dbo.Customers</c> lacks. An index on the one table would fix the broken lookup too, so the sample keeps a copy
/// to show both side by side. docs/problems/2-missing-index.md says more.
/// </summary>
public sealed class IndexedCustomer
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public required string Email { get; set; }
    public required string Country { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class Product
{
    public int Id { get; set; }
    public required string Sku { get; set; }
    public required string Name { get; set; }
    public int CategoryId { get; set; }
    public decimal Price { get; set; }

    /// <summary>Long marketing text, 1 to 3 KB. Planted problem 5 drags it along when only three columns are needed.</summary>
    public required string Description { get; set; }
}

public sealed class Order
{
    public int Id { get; set; }
    public int CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public DateTime OrderDate { get; set; }
    public OrderStatus Status { get; set; }
    public decimal Total { get; set; }
    public List<OrderLine> Lines { get; } = [];
}

public sealed class OrderLine
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public int ProductId { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

/// <summary>Stored as text. Heavily skewed on purpose: almost every order is delivered, a handful are on hold.</summary>
public enum OrderStatus
{
    Pending,
    Shipped,
    Delivered,
    Cancelled,
    OnHold,
}
