using System.Net.Http.Json;

using Orderflow.Orders.Api;

namespace Orderflow.Orders.Tests;

/// <summary>What the shop's page does: send a basket with a key.</summary>
public static class Shop
{
    public static async Task<HttpResponseMessage> PlaceAsync(this HttpClient client, string? key, params (string Sku, int Quantity)[] basket)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/orders")
        {
            Content = JsonContent.Create(new { lines = basket.Select(line => new { sku = line.Sku, quantity = line.Quantity }) }),
        };
        if (key is not null)
        {
            request.Headers.TryAddWithoutValidation(OrderEndpoints.KeyHeader, key);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static async Task<OrderResponse> OrderAsync(this HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<OrderResponse>(TestContext.Current.CancellationToken)
            ?? throw new InvalidOperationException("The answer had no order in it.");
}
