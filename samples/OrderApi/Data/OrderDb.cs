using Microsoft.EntityFrameworkCore;

namespace OrderApi.Data;

public sealed class OrderDb(DbContextOptions<OrderDb> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderLine> OrderLines => Set<OrderLine>();

    /// <summary>Problem 2's fix: <c>fixed.Customers</c>, a copy of the customers with an index on <c>Email</c>.</summary>
    public DbSet<IndexedCustomer> IndexedCustomers => Set<IndexedCustomer>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Ids come from the seeder, so the same seed gives the same rows, and SqlBulkCopy writes them as they are.
        modelBuilder.Entity<Customer>(customer =>
        {
            customer.Property(c => c.Id).ValueGeneratedNever();
            customer.Property(c => c.Name).HasMaxLength(100);

            // Planted problem 2: no index on Email, so finding a customer by email scans them all.
            customer.Property(c => c.Email).HasMaxLength(200);
            customer.Property(c => c.Country).HasMaxLength(2).IsUnicode(false).IsFixedLength();
        });

        // Problem 2's fix: the same table and rows in the fixed schema, plus the index dbo.Customers lacks.
        modelBuilder.Entity<IndexedCustomer>(customer =>
        {
            customer.ToTable("Customers", "fixed");
            customer.Property(c => c.Id).ValueGeneratedNever();
            customer.Property(c => c.Name).HasMaxLength(100);
            customer.Property(c => c.Email).HasMaxLength(200);
            customer.Property(c => c.Country).HasMaxLength(2).IsUnicode(false).IsFixedLength();
            customer.HasIndex(c => c.Email).IsUnique().HasDatabaseName("IX_Customers_Email");
        });

        modelBuilder.Entity<Product>(product =>
        {
            product.Property(p => p.Id).ValueGeneratedNever();
            product.Property(p => p.Sku).HasMaxLength(20).IsUnicode(false);
            product.Property(p => p.Name).HasMaxLength(200);
            product.Property(p => p.Price).HasPrecision(10, 2);
            product.HasIndex(p => p.CategoryId);
        });

        modelBuilder.Entity<Order>(order =>
        {
            order.Property(o => o.Id).ValueGeneratedNever();
            order.Property(o => o.Status).HasConversion<string>().HasMaxLength(12).IsUnicode(false);
            order.Property(o => o.Total).HasPrecision(12, 2);

            // Covers the monthly sales report when it filters on a range. Planted problem 3 wraps the column in
            // DATEPART, so this index can only be scanned.
            order.HasIndex(o => o.OrderDate).IncludeProperties(o => o.Total);

            // Planted problem 4: Status alone, no Total, so a sum by status needs a key lookup per row. Cheap for a
            // rare status, ruinous for the common one when the rare one's plan is reused.
            order.HasIndex(o => o.Status);

            order.HasMany(o => o.Lines).WithOne().HasForeignKey(l => l.OrderId);
        });

        modelBuilder.Entity<OrderLine>(line =>
        {
            line.Property(l => l.Id).ValueGeneratedNever();
            line.Property(l => l.UnitPrice).HasPrecision(10, 2);
            line.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId);
        });
    }
}
