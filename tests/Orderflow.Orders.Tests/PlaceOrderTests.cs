using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

using Orderflow.Messaging.Contracts;
using Orderflow.Orders.Api;
using Orderflow.Testing;

namespace Orderflow.Orders.Tests;

public sealed class PlaceOrderTests(PostgresFixture postgres)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_order_is_accepted_and_can_be_read_back()
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();

        using var response = await client.PlaceAsync("basket-81", ("MUG-BLUE", 2), ("TEA-GREEN", 1));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.False(response.Headers.Contains(OrderEndpoints.RepeatedHeader));
        var order = await response.OrderAsync();
        Assert.Equal("pending", order.Status);
        Assert.Equal(3150, order.TotalCents);
        Assert.Equal(app.Clock.GetUtcNow(), order.PlacedAt);
        Assert.Equal([new("MUG-BLUE", 2, 1250), new("TEA-GREEN", 1, 650)], order.Lines);

        Assert.Equal($"/orders/{order.Id}", response.Headers.Location?.ToString());
        Assert.Equivalent(order, await client.GetFromJsonAsync<OrderResponse>(response.Headers.Location, Cancel), strict: true);
    }

    [Fact]
    public async Task The_order_and_its_message_are_saved_together()
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();

        var order = await (await client.PlaceAsync("k", ("MUG-BLUE", 2), ("TEA-GREEN", 1))).OrderAsync();

        await using var db = app.Db();
        var message = Assert.Single(await db.Outbox.ToListAsync(Cancel));
        Assert.Equal(("orders", "order.placed", order.Id), (message.Topic, message.Type, message.OrderId));
        Assert.Null(message.SentAt);
        Assert.Equivalent(
            new OrderPlaced(order.Id, 3150, [new("MUG-BLUE", 2), new("TEA-GREEN", 1)]),
            JsonSerializer.Deserialize<OrderPlaced>(message.Body, JsonSerializerOptions.Web),
            strict: true);
    }

    /// <summary>The database is made to refuse one of the two, whichever it is, and then neither may be there.</summary>
    [Theory]
    [InlineData("outbox_messages")]
    [InlineData("orders")]
    [InlineData("order_lines")]
    public async Task If_one_part_cannot_be_saved_nothing_is(string refused)
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();
        await using var db = app.Db();
#pragma warning disable EF1002 // The table names are the three above.
        await db.Database.ExecuteSqlRawAsync($"ALTER TABLE {refused} ADD CONSTRAINT refuse CHECK (false)", Cancel);

        using var response = await client.PlaceAsync("k", ("MUG-BLUE", 1));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(0, await db.Orders.CountAsync(Cancel));
        Assert.Equal(0, await db.Outbox.CountAsync(Cancel));

        // And the same key works once the trouble is over, so the customer's retry goes through.
        await db.Database.ExecuteSqlRawAsync($"ALTER TABLE {refused} DROP CONSTRAINT refuse", Cancel);
#pragma warning restore EF1002
        using var retry = await client.PlaceAsync("k", ("MUG-BLUE", 1));
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        Assert.Equal(1, await db.Orders.CountAsync(Cancel));
        Assert.Equal(1, await db.Outbox.CountAsync(Cancel));
    }

    [Fact]
    public async Task The_same_key_gives_back_the_first_order()
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();
        var first = await (await client.PlaceAsync("k", ("MUG-BLUE", 2), ("TEA-GREEN", 1))).OrderAsync();
        app.Clock.Advance(TimeSpan.FromHours(1));

        // The same basket, listed the other way round.
        using var response = await client.PlaceAsync("k", ("TEA-GREEN", 1), ("MUG-BLUE", 2));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(["true"], response.Headers.GetValues(OrderEndpoints.RepeatedHeader));
        Assert.Equivalent(first, await response.OrderAsync(), strict: true);
        await using var db = app.Db();
        Assert.Equal(1, await db.Orders.CountAsync(Cancel));
        Assert.Equal(1, await db.Outbox.CountAsync(Cancel));
    }

    [Fact]
    public async Task Twenty_requests_with_one_key_at_the_same_moment_make_one_order()
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => client.PlaceAsync("k", ("MUG-BLUE", 1))));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Accepted, response.StatusCode));
        var orders = await Task.WhenAll(responses.Select(response => response.OrderAsync()));
        Assert.Single(orders.Select(order => order.Id).Distinct());
        Assert.Equal(19, responses.Count(response => response.Headers.Contains(OrderEndpoints.RepeatedHeader)));
        await using var db = app.Db();
        Assert.Equal(1, await db.Orders.CountAsync(Cancel));
        Assert.Equal(1, await db.Outbox.CountAsync(Cancel));
    }

    [Theory]
    [InlineData("MUG-BLUE", 2)]
    [InlineData("MUG-WHITE", 1)]
    public async Task The_same_key_with_another_basket_is_refused(string sku, int quantity)
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();
        await client.PlaceAsync("k", ("MUG-BLUE", 1));

        using var response = await client.PlaceAsync("k", (sku, quantity));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        await using var db = app.Db();
        Assert.Equal(1, await db.Orders.CountAsync(Cancel));
        Assert.Equal(1, await db.Outbox.CountAsync(Cancel));
    }

    [Fact]
    public async Task Two_keys_are_two_orders_even_with_the_same_basket()
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();

        var first = await (await client.PlaceAsync("a", ("MUG-BLUE", 1))).OrderAsync();
        var second = await (await client.PlaceAsync("b", ("MUG-BLUE", 1))).OrderAsync();

        Assert.NotEqual(first.Id, second.Id);
        await using var db = app.Db();
        Assert.Equal(2, await db.Outbox.CountAsync(Cancel));
    }

    [Fact]
    public async Task A_price_change_does_not_touch_an_order_already_placed()
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();
        var before = await (await client.PlaceAsync("a", ("MUG-BLUE", 1))).OrderAsync();
        await using var db = app.Db();
        await db.Products.Where(p => p.Sku == "MUG-BLUE").ExecuteUpdateAsync(p => p.SetProperty(x => x.PriceCents, 9999), Cancel);

        var repeated = await (await client.PlaceAsync("a", ("MUG-BLUE", 1))).OrderAsync();
        var after = await (await client.PlaceAsync("b", ("MUG-BLUE", 1))).OrderAsync();

        Assert.Equal((1250, 1250, 9999), (before.TotalCents, repeated.TotalCents, after.TotalCents));
    }

    [Fact]
    public async Task A_price_in_the_request_is_ignored()
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Add(OrderEndpoints.KeyHeader, "k");

        using var response = await client.PostAsync(
            "/orders",
            Json("""{"totalCents":1,"lines":[{"sku":"MUG-BLUE","quantity":1,"unitPriceCents":1}]}"""),
            Cancel);

        Assert.Equal(1250, (await response.OrderAsync()).TotalCents);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task Without_a_key_nothing_is_ordered(string? key)
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();

        using var response = await client.PlaceAsync(key, ("MUG-BLUE", 1));

        await AssertRefusedAsync(app, response, OrderEndpoints.KeyHeader);
    }

    [Theory]
    [InlineData(255, HttpStatusCode.Accepted)]
    [InlineData(256, HttpStatusCode.BadRequest)]
    public async Task A_key_can_be_255_characters_long(int length, HttpStatusCode expected)
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();

        using var response = await client.PlaceAsync(new string('k', length), ("MUG-BLUE", 1));

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"lines":null}""")]
    [InlineData("""{"lines":[]}""")]
    [InlineData("""{"lines":[null]}""")]
    [InlineData("""{"lines":[{"quantity":1}]}""")]
    [InlineData("""{"lines":[{"sku":"MUG-BLUE"}]}""")]
    [InlineData("""{"lines":[{"sku":"MUG-BLUE","quantity":0}]}""")]
    [InlineData("""{"lines":[{"sku":"MUG-BLUE","quantity":-1}]}""")]
    [InlineData("""{"lines":[{"sku":"MUG-BLUE","quantity":101}]}""")]
    [InlineData("""{"lines":[{"sku":"MUG\u0000BLUE","quantity":1}]}""")]
    [InlineData("""{"lines":[{"sku":"MUG-BLUE","quantity":1},{"sku":"MUG-BLUE","quantity":1}]}""")]
    public async Task A_basket_that_makes_no_sense_is_refused(string body)
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Add(OrderEndpoints.KeyHeader, "k");

        using var response = await client.PostAsync("/orders", Json(body), Cancel);

        await AssertRefusedAsync(app, response, "lines");
    }

    [Fact]
    public async Task More_than_fifty_lines_are_refused()
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();

        using var response = await client.PlaceAsync("k", [.. Enumerable.Range(0, 51).Select(i => ($"SKU-{i}", 1))]);

        await AssertRefusedAsync(app, response, "lines");
    }

    [Fact]
    public async Task A_product_that_is_not_in_the_catalogue_is_named()
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();

        using var response = await client.PlaceAsync("k", ("MUG-BLUE", 1), ("MUG-GREEN", 1));

        var problem = await AssertRefusedAsync(app, response, "lines");
        Assert.Contains("MUG-GREEN", problem);
        Assert.DoesNotContain("MUG-BLUE", problem);
    }

    [Fact]
    public async Task An_order_that_does_not_exist_is_not_found()
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();

        using var response = await client.GetAsync($"/orders/{Guid.NewGuid()}", Cancel);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task The_catalogue_lists_every_product_with_its_price()
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();

        var products = await client.GetFromJsonAsync<List<ProductResponse>>("/products", Cancel);

        Assert.Equal(12, products!.Count);
        Assert.Contains(new ProductResponse("MUG-BLUE", "Blue mug", 1250), products);
    }

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static async Task<string> AssertRefusedAsync(OrdersApp app, HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Cancel);
        var errors = Assert.Single(problem!.Errors);
        Assert.Equal(field, errors.Key);
        await using var db = app.Db();
        Assert.Equal(0, await db.Orders.CountAsync(Cancel));
        Assert.Equal(0, await db.Outbox.CountAsync(Cancel));
        return Assert.Single(errors.Value);
    }
}
