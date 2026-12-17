using OrderApi.Clinic;
using OrderApi.Data;

namespace SqlClinic.Bench;

/// <summary>What each benchmark asks for: the values the <c>report</c> command's workload uses.</summary>
internal static class Inputs
{
    /// <summary>Problem 1: the 50 most recent orders, the endpoint's default.</summary>
    public const int Take = 50;

    /// <summary>Problem 3: one month of the year the seed covers.</summary>
    public const int Year = 2025;

    public const int Month = 3;

    /// <summary>
    /// Problem 4: the common status, through the plan compiled for the rare one, a key lookup per row. The other way
    /// round, the rare status through the common one's plan, costs one scan of the table: slower than a seek, but
    /// nothing like a key lookup for every order.
    /// </summary>
    public const OrderStatus RareStatus = OrderStatus.OnHold;

    public const OrderStatus CommonStatus = OrderStatus.Delivered;

    /// <summary>Problem 5: one category's price list, 532 products on the full seed.</summary>
    public const int Category = 3;

    /// <summary>Problem 2: a customer who exists, the first the workload looks up.</summary>
    public static async Task<string> EmailAsync(string connectionString) =>
        (await Examination.SampleEmailsAsync(connectionString))[0];
}
