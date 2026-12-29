using System.Net.Http.Json;

using Microsoft.EntityFrameworkCore;

using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Inbox;
using Orderflow.Orders.Api;
using Orderflow.Testing;

namespace Orderflow.Orders.Tests;

public sealed class AnswerTests(PostgresFixture postgres)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static async Task<Guid> PlaceAsync(OrdersApp app)
    {
        using var client = app.CreateClient();
        return (await (await client.PlaceAsync(Guid.NewGuid().ToString(), ("MUG-BLUE", 1))).OrderAsync()).Id;
    }

    private static async Task<OrderResponse> ReadAsync(OrdersApp app, Guid id)
    {
        using var client = app.CreateClient();
        return (await client.GetFromJsonAsync<OrderResponse>($"/orders/{id}", Cancel))!;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_order_is_confirmed_when_both_said_yes_whoever_was_first(bool paymentFirst)
    {
        await using var app = postgres.NewApp();
        var id = await PlaceAsync(app);
        Task<InboxResult> Payment() => app.HandleAsync(new PaymentTaken(id, 1250));
        Task<InboxResult> Stock() => app.HandleAsync(new StockReserved(id));

        await (paymentFirst ? Payment() : Stock());
        Assert.Equal("pending", (await ReadAsync(app, id)).Status);

        app.Clock.Advance(TimeSpan.FromSeconds(3));
        await (paymentFirst ? Stock() : Payment());

        Assert.Equal(("confirmed", null), await StatusAsync(app, id));
        Assert.Empty(await app.SentAsync<OrderCancelled>());
        await using var db = app.Db();
        Assert.Equal(app.Clock.GetUtcNow(), (await db.Orders.SingleAsync(Cancel)).SettledAt);
    }

    /// <summary>Without the lock in the inbox, each answer finds the other missing, and the order stays pending for ever.</summary>
    [Fact]
    public async Task Two_answers_at_the_same_moment_confirm_every_order()
    {
        await using var app = postgres.NewApp();
        var ids = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => PlaceAsync(app)));

        foreach (var id in ids)
        {
            await Task.WhenAll(app.HandleAsync(new PaymentTaken(id, 1250)), app.HandleAsync(new StockReserved(id)));
        }

        await using var db = app.Db();
        Assert.Equal(40, await db.Orders.CountAsync(o => o.Status == Data.OrderStatus.Confirmed, Cancel));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task When_the_payment_is_declined_the_order_is_cancelled_and_stock_hears_of_it(bool stockAnsweredFirst)
    {
        await using var app = postgres.NewApp();
        var id = await PlaceAsync(app);
        if (stockAnsweredFirst)
        {
            await app.HandleAsync(new StockReserved(id));
        }

        await app.HandleAsync(new PaymentDeclined(id, "over the limit"));

        Assert.Equal(("cancelled", "payment declined: over the limit"), await StatusAsync(app, id));
        Assert.Equal([new OrderCancelled(id, "payment declined: over the limit")], await app.SentAsync<OrderCancelled>());

        // A yes that comes too late changes nothing.
        if (!stockAnsweredFirst)
        {
            await app.HandleAsync(new StockReserved(id));
            Assert.Equal(("cancelled", "payment declined: over the limit"), await StatusAsync(app, id));
            Assert.Single(await app.SentAsync<OrderCancelled>());
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task When_there_is_not_enough_stock_the_order_is_cancelled_and_payments_hears_of_it(bool paymentAnsweredFirst)
    {
        await using var app = postgres.NewApp();
        var id = await PlaceAsync(app);
        if (paymentAnsweredFirst)
        {
            await app.HandleAsync(new PaymentTaken(id, 1250));
        }

        await app.HandleAsync(new StockRejected(id, "not enough of MUG-BLUE"));

        Assert.Equal(("cancelled", "not enough of MUG-BLUE"), await StatusAsync(app, id));
        Assert.Equal([new OrderCancelled(id, "not enough of MUG-BLUE")], await app.SentAsync<OrderCancelled>());

        if (!paymentAnsweredFirst)
        {
            await app.HandleAsync(new PaymentTaken(id, 1250));
            Assert.Equal(("cancelled", "not enough of MUG-BLUE"), await StatusAsync(app, id));
            Assert.Single(await app.SentAsync<OrderCancelled>());
        }
    }

    [Fact]
    public async Task Two_noes_cancel_the_order_once_with_the_first_reason()
    {
        await using var app = postgres.NewApp();
        var id = await PlaceAsync(app);

        await app.HandleAsync(new StockRejected(id, "not enough of MUG-BLUE"));
        await app.HandleAsync(new PaymentDeclined(id, "over the limit"));

        Assert.Equal(("cancelled", "not enough of MUG-BLUE"), await StatusAsync(app, id));
        Assert.Single(await app.SentAsync<OrderCancelled>());
    }

    [Fact]
    public async Task A_copy_of_an_answer_does_not_count_as_the_other_answer()
    {
        await using var app = postgres.NewApp();
        var id = await PlaceAsync(app);
        var message = Guid.NewGuid();

        Assert.Equal(InboxResult.Handled, await app.HandleAsync(new PaymentTaken(id, 1250), message));
        Assert.Equal(InboxResult.Repeated, await app.HandleAsync(new PaymentTaken(id, 1250), message));

        Assert.Equal("pending", (await ReadAsync(app, id)).Status);
    }

    [Fact]
    public async Task An_answer_about_an_order_that_does_not_exist_fails_and_can_be_tried_again()
    {
        await using var app = postgres.NewApp();

        await Assert.ThrowsAsync<InvalidOperationException>(() => app.HandleAsync(new StockReserved(Guid.NewGuid())));

        await using var db = app.Db();
        Assert.Equal(0, await db.Inbox.CountAsync(Cancel));
    }

    private static async Task<(string Status, string? Reason)> StatusAsync(OrdersApp app, Guid id)
    {
        var order = await ReadAsync(app, id);
        return (order.Status, order.CancelReason);
    }
}
