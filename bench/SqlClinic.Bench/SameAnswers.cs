using System.Text.Json;

using OrderApi.Data;
using OrderApi.Problems;

namespace SqlClinic.Bench;

/// <summary>
/// Before timing anything, checks that each fix gives the same answer as its problem on the full seed, so the
/// benchmark compares two ways of getting one result. The tests prove the same on the small seed.
/// </summary>
internal static class SameAnswers
{
    public static async Task CheckAsync(string connectionString, TextWriter log)
    {
        var options = Database.Options(connectionString);
        var email = await Inputs.EmailAsync(connectionString);

        async Task Same<T>(string problem, Func<OrderDb, Task<T>> slow, Func<OrderDb, Task<T>> fixedQuery)
        {
            string Answer(T value) => JsonSerializer.Serialize(value);
            await using var first = new OrderDb(options);
            await using var second = new OrderDb(options);
            var (before, after) = (Answer(await slow(first)), Answer(await fixedQuery(second)));
            if (before != after)
            {
                throw new InvalidOperationException($"{problem}: the fix answers differently.\nProblem: {before}\nFix:     {after}");
            }

            log.WriteLine($"  {problem}: the same answer, {before.Length:N0} characters of JSON.");
        }

        log.WriteLine("Checking each fix answers the same as its problem:");
        await Same("1. N+1 queries", db => RecentOrders.SlowAsync(db, Inputs.Take), db => RecentOrders.FixedAsync(db, Inputs.Take));
        await Same("2. Missing index", db => CustomerLookup.SlowAsync(db, email), db => CustomerLookup.FixedAsync(db, email));
        await Same("3. Function on a column",
            db => MonthlySales.SlowAsync(db, Inputs.Year, Inputs.Month), db => MonthlySales.FixedAsync(db, Inputs.Year, Inputs.Month));
        foreach (var status in new[] { Inputs.RareStatus, Inputs.CommonStatus })
        {
            await Same($"4. Parameter sniffing ({status})",
                db => StatusStats.SlowAsync(db, status), db => StatusStats.FixedAsync(db, status));
        }

        await Same("5. Over-fetching", db => PriceList.SlowAsync(db, Inputs.Category), db => PriceList.FixedAsync(db, Inputs.Category));
    }
}
