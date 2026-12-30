using System.Text.Encodings.Web;
using System.Text.Json;

namespace Orderflow.Chaos;

/// <param name="MedianMs">From placing an order to its answer. While services are being killed, this is mostly the killing.</param>
public sealed record Result(
    int Seed,
    bool Safeguards,
    int Orders,
    int Confirmed,
    int Cancelled,
    IReadOnlyDictionary<string, int> Kills,
    int RepeatedRequests,
    int LostAnswers,
    int GaveUp,
    int Lost,
    int Doubled,
    int Wrong,
    long MedianMs,
    long P95Ms)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static Result From(Options options, Shop shop, Killer killer, Books books, Findings findings)
    {
        var orders = books.Orders.Where(order => order.Key != Shop.WarmUpKey).ToList();
        var times = orders
            .Where(order => order.SettledAt is not null)
            .Select(order => (long)(order.SettledAt!.Value - order.PlacedAt).TotalMilliseconds)
            .Order()
            .ToList();
        return new Result(
            options.Seed,
            options.Safeguards,
            orders.Count,
            orders.Count(order => order.Status == "Confirmed"),
            orders.Count(order => order.Status == "Cancelled"),
            killer.Kills,
            shop.RepeatedRequests,
            shop.LostAnswers,
            shop.GaveUp,
            findings.Lost.Count,
            findings.Doubled.Count,
            findings.Wrong.Count,
            At(times, 0.50),
            At(times, 0.95));
    }

    public override string ToString() => $"""
        orders             {Orders}: {Confirmed} confirmed, {Cancelled} cancelled
        kills              {Kills.Values.Sum()}: {string.Join(", ", Kills.Select(kill => $"{kill.Key} {kill.Value}"))}
        requests repeated  {RepeatedRequests}, and {LostAnswers} of those orders had already been saved
        order to answer    {MedianMs:N0} ms median, {P95Ms:N0} ms at the 95th percentile
        lost               {Lost}
        doubled            {Doubled}
        wrong              {Wrong}
        """;

    /// <summary>The nearest value: with 100 times, the 95th percentile is the 95th of them.</summary>
    private static long At(List<long> sorted, double part) => sorted.Count == 0 ? 0 : sorted[(int)Math.Ceiling(part * sorted.Count) - 1];
}
