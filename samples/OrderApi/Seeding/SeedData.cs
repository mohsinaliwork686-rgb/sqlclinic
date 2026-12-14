using System.Text;

using OrderApi.Data;

namespace OrderApi.Seeding;

/// <summary>
/// The sample's rows, made from one seeded <see cref="Random"/>: the same size and seed always give the same rows.
/// Plain lists, because the bulk writer streams them in chunks and the tests check them without a database.
/// </summary>
public sealed class SeedData
{
    public required IReadOnlyList<Customer> Customers { get; init; }
    public required IReadOnlyList<Product> Products { get; init; }
    public required IReadOnlyList<Order> Orders { get; init; }
    public required IReadOnlyList<OrderLine> Lines { get; init; }

    public int TotalRows => Customers.Count + Products.Count + Orders.Count + Lines.Count;

    public static readonly DateTime FirstOrderDate = new(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    public static readonly DateTime LastOrderDate = new(2025, 12, 31, 23, 59, 59, DateTimeKind.Utc);

    public static SeedData Generate(SeedSize size)
    {
        var random = new Random(size.RandomSeed);
        var customers = MakeCustomers(random, size.Customers);
        var products = MakeProducts(random, size.Products);
        var (orders, lines) = MakeOrders(random, size, products);
        return new SeedData { Customers = customers, Products = products, Orders = orders, Lines = lines };
    }

    private static List<Customer> MakeCustomers(Random random, int count)
    {
        var customers = new List<Customer>(count);
        for (var id = 1; id <= count; id++)
        {
            var first = Pick(random, FirstNames);
            var last = Pick(random, LastNames);
            customers.Add(new Customer
            {
                Id = id,
                Name = $"{first} {last}",
                Email = $"{first}.{last}.{id}@example.com".ToLowerInvariant(),
                Country = Pick(random, Countries),
                CreatedAt = FirstOrderDate.AddDays(-random.Next(0, 730)).AddSeconds(random.Next(0, 86_400)),
            });
        }

        return customers;
    }

    private static List<Product> MakeProducts(Random random, int count)
    {
        var products = new List<Product>(count);
        for (var id = 1; id <= count; id++)
        {
            var name = $"{Pick(random, Adjectives)} {Pick(random, Nouns)}";
            products.Add(new Product
            {
                Id = id,
                Sku = $"SKU-{id:D6}",
                Name = name,
                CategoryId = random.Next(1, SeedSize.Categories + 1),
                Price = Math.Round((decimal)(random.NextDouble() * 499 + 1), 2),
                Description = Describe(random, name, minLength: 1_000, maxLength: 3_000),
            });
        }

        return products;
    }

    private static (List<Order> Orders, List<OrderLine> Lines) MakeOrders(Random random, SeedSize size, List<Product> products)
    {
        var orders = new List<Order>(size.Orders);
        var lines = new List<OrderLine>(size.Orders * 3);
        var span = (LastOrderDate - FirstOrderDate).TotalSeconds;
        var lineId = 0;

        for (var id = 1; id <= size.Orders; id++)
        {
            var order = new Order
            {
                Id = id,
                CustomerId = random.Next(1, size.Customers + 1),
                OrderDate = FirstOrderDate.AddSeconds(Math.Floor(random.NextDouble() * span)),
                Status = StatusFor(random, id),
            };

            var lineCount = random.Next(1, SeedSize.MaxLinesPerOrder + 1);
            var total = 0m;
            for (var n = 0; n < lineCount; n++)
            {
                var product = products[random.Next(products.Count)];
                var quantity = random.Next(1, 6);
                lines.Add(new OrderLine
                {
                    Id = ++lineId,
                    OrderId = id,
                    ProductId = product.Id,
                    Quantity = quantity,
                    UnitPrice = product.Price,
                });
                total += product.Price * quantity;
            }

            order.Total = total;
            orders.Add(order);
        }

        return (orders, lines);
    }

    /// <summary>About 94% delivered, a few percent shipped, pending or cancelled, and one in 5,000 on hold.</summary>
    private static OrderStatus StatusFor(Random random, int orderId)
    {
        var roll = random.Next(100);
        if (orderId % SeedSize.OnHoldEvery == 0)
        {
            return OrderStatus.OnHold;
        }

        return roll switch
        {
            < 94 => OrderStatus.Delivered,
            < 97 => OrderStatus.Shipped,
            < 99 => OrderStatus.Pending,
            _ => OrderStatus.Cancelled,
        };
    }

    private static string Describe(Random random, string name, int minLength, int maxLength)
    {
        var target = random.Next(minLength, maxLength + 1);
        var text = new StringBuilder(target + 16);
        text.Append(name).Append('.');
        while (text.Length < target)
        {
            text.Append(' ').Append(Pick(random, Words));
        }

        text.Length = target;
        return text.ToString();
    }

    private static T Pick<T>(Random random, T[] items) => items[random.Next(items.Length)];

    private static readonly string[] FirstNames =
    [
        "Amira", "Ben", "Chloe", "Daniel", "Elena", "Farah", "George", "Hana", "Ivan", "Jade", "Karim", "Lena",
        "Marco", "Nadia", "Omar", "Priya", "Quinn", "Rosa", "Sami", "Tara", "Umar", "Vera", "Will", "Yusuf", "Zoe",
    ];

    private static readonly string[] LastNames =
    [
        "Ahmed", "Brown", "Costa", "Dubois", "Evans", "Fischer", "Garcia", "Hughes", "Ito", "Jansen", "Khan", "Larsen",
        "Martin", "Novak", "Okafor", "Patel", "Quist", "Rossi", "Silva", "Taylor", "Usman", "Visser", "Wright", "Young",
    ];

    // Skewed on purpose: some countries are far more common than others, like real customers.
    private static readonly string[] Countries =
    [
        "GB", "GB", "GB", "GB", "DE", "DE", "DE", "FR", "FR", "NL", "US", "US", "PK", "ES", "IT", "SE", "PL", "IE",
    ];

    private static readonly string[] Adjectives =
    [
        "Compact", "Classic", "Deluxe", "Everyday", "Folding", "Heavy-duty", "Insulated", "Lightweight", "Modular",
        "Portable", "Quiet", "Recycled", "Rugged", "Slim", "Smart", "Stackable", "Waterproof", "Wireless",
    ];

    private static readonly string[] Nouns =
    [
        "Backpack", "Bottle", "Chair", "Desk Lamp", "Drill", "Headphones", "Kettle", "Keyboard", "Lunch Box", "Mug",
        "Notebook", "Organiser", "Pan", "Speaker", "Stool", "Tent", "Toolbox", "Umbrella", "Water Filter", "Whisk",
    ];

    private static readonly string[] Words =
    [
        "built", "for", "daily", "use", "with", "a", "durable", "finish", "and", "simple", "care", "the", "design",
        "keeps", "everything", "in", "place", "while", "staying", "easy", "to", "carry", "made", "from", "tested",
        "materials", "comfortable", "grip", "reliable", "performance", "every", "season", "home", "office", "travel",
        "outdoor", "fits", "most", "spaces", "quick", "setup", "no", "tools", "needed", "two", "year", "warranty",
    ];
}
