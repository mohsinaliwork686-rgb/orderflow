using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;

namespace Orderflow.Chaos;

/// <summary>
/// The customers. When one gets no answer, it asks again with the same key, as a browser or an app would. One in ten
/// presses the button twice.
/// </summary>
public sealed class Shop(HttpClient orders, int seed)
{
    public const string WarmUpKey = "warm-up";

    private static readonly string[] _products =
        ["BEANS-DARK", "BEANS-LIGHT", "FILTER-100", "MUG-BLUE", "MUG-WHITE", "POT-GLASS", "PRESS-1L", "SCALE-POCKET", "TEA-BLACK", "TEA-GREEN"];

    private static readonly TimeSpan _patience = TimeSpan.FromMinutes(3);

    private readonly ConcurrentQueue<Accepted> _accepted = new();
    private int _repeatedRequests;
    private int _lostAnswers;
    private int _gaveUp;

    /// <summary>Every answer that said "we have your order".</summary>
    public IReadOnlyCollection<Accepted> Accepted => _accepted;

    /// <summary>Requests that got no answer, or an error, and were sent again.</summary>
    public int RepeatedRequests => _repeatedRequests;

    /// <summary>Orders that were saved although the customer never got the answer. Without a key, each would now be two orders.</summary>
    public int LostAnswers => _lostAnswers;

    /// <summary>Customers who never got a yes. Nobody promised them anything, so these aren't lost orders.</summary>
    public int GaveUp => _gaveUp;

    /// <summary>
    /// Sends one order all the way through before the shop opens. The services answer long before the broker is awake, and
    /// the orders that pile up until then would hit its speed limit all at once.
    /// </summary>
    public async Task WarmUpAsync()
    {
        await OrderAsync(WarmUpKey, [new("TEA-GREEN", 1)]);
        var id = _accepted.Single().OrderId;
        var giveUpAt = DateTime.UtcNow + _patience;
        while ((await orders.GetFromJsonAsync<OrderAnswer>($"/orders/{id}"))?.Status is not "confirmed")
        {
            if (DateTime.UtcNow > giveUpAt)
            {
                throw new TimeoutException("The first order never came through.");
            }

            await Task.Delay(500);
        }
    }

    public async Task OpenAsync(TimeSpan duration, int rate)
    {
        var random = new Random(seed);
        var customers = new List<Task>();
        using var next = new PeriodicTimer(TimeSpan.FromSeconds(1.0 / rate));
        for (var i = 0; i < duration.TotalSeconds * rate; i++)
        {
            await next.WaitForNextTickAsync();
            var key = $"chaos-{seed}-{i}";
            var basket = Basket(random);
            customers.Add(OrderAsync(key, basket));
            if (random.Next(10) == 0)
            {
                customers.Add(OrderAsync(key, basket));
            }
        }

        await Task.WhenAll(customers);
    }

    /// <summary>Most orders are fine. Some are over the card's limit, some want more than there is, and a few are both.</summary>
    private static Line[] Basket(Random random)
    {
        Line tooExpensive = new("KETTLE-STEEL", 16), tooMany = new("GRINDER-HAND", 6);
        return random.Next(100) switch
        {
            < 8 => [tooExpensive],
            < 16 => [tooMany],
            < 20 => [tooExpensive, tooMany],
            _ => [.. random.GetItems(_products, random.Next(1, 4)).Distinct().Select(sku => new Line(sku, random.Next(1, 3)))],
        };
    }

    private async Task OrderAsync(string key, Line[] basket)
    {
        var giveUpAt = DateTime.UtcNow + _patience;
        for (var tries = 1; DateTime.UtcNow < giveUpAt; tries++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/orders") { Content = JsonContent.Create(new { lines = basket }) };
                request.Headers.Add("Idempotency-Key", key);
                using var response = await orders.SendAsync(request);
                if (response.StatusCode == HttpStatusCode.Accepted)
                {
                    var order = await response.Content.ReadFromJsonAsync<OrderAnswer>() ?? throw new HttpRequestException("An empty answer.");
                    var first = _accepted.All(answer => answer.Key != key);
                    _accepted.Enqueue(new Accepted(key, order.Id));
                    if (first && tries > 1 && response.Headers.Contains("Idempotency-Replayed"))
                    {
                        Interlocked.Increment(ref _lostAnswers);
                    }

                    return;
                }

                if ((int)response.StatusCode < 500)
                {
                    throw new InvalidOperationException($"{key} was refused: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                }
            }
            catch (Exception error) when (error is HttpRequestException or IOException or TaskCanceledException)
            {
                // Killed before it could answer, or not up again yet. The customer can't tell whether the order was saved.
            }

            Interlocked.Increment(ref _repeatedRequests);
            await Task.Delay(500);
        }

        Interlocked.Increment(ref _gaveUp);
    }

    private sealed record Line(string Sku, int Quantity);

    private sealed record OrderAnswer(Guid Id, string Status);
}

public sealed record Accepted(string Key, Guid OrderId);
