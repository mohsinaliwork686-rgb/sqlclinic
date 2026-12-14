namespace OrderApi.Seeding;

/// <summary>How much data to make. Every size has the same shape and the same status skew.</summary>
public sealed record SeedSize(int Customers, int Products, int Orders, int RandomSeed = 20261214)
{
    /// <summary>About a million rows: 100k customers, 10k products, 250k orders and about 625k order lines.</summary>
    public static SeedSize Full { get; } = new(Customers: 100_000, Products: 10_000, Orders: 250_000);

    /// <summary>For tests: loads in seconds, and the planted problems still behave the same way.</summary>
    public static SeedSize Small { get; } = new(Customers: 2_000, Products: 500, Orders: 20_000);

    public const int Categories = 20;
    public const int MaxLinesPerOrder = 4;

    /// <summary>One order in this many is on hold, so the rarest status has a fixed, tiny count at every size.</summary>
    public const int OnHoldEvery = 5_000;
}
