using System.Net;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;

using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Inbox;
using Orderflow.Payments.Data;
using Orderflow.Payments.Provider;
using Orderflow.Testing;

using static Orderflow.Payments.Provider.LedgerEntryKind;

namespace Orderflow.Payments.Tests;

public sealed class PaymentTests(PostgresFixture postgres)
{
    private readonly Guid _order = Guid.NewGuid();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private OrderPlaced Placed(long cents = 3150) => new(_order, cents, [new("MUG-BLUE", 2)]);

    private OrderCancelled Cancelled() => new(_order, "not enough of MUG-BLUE");

    [Theory]
    [InlineData(3150)]
    [InlineData(FakePaymentProvider.CardLimitCents)]
    public async Task An_order_is_paid_once_and_the_answer_goes_out(long cents)
    {
        await using var app = postgres.NewApp();

        await app.HandleAsync(Placed(cents));

        Assert.Equal([(Charge, cents)], await app.BooksAsync(_order));
        var payment = await app.PaymentAsync(_order);
        Assert.Equal((PaymentStatus.Taken, cents, app.Clock.GetUtcNow()), (payment!.Status, payment.AmountCents, payment.UpdatedAt));
        Assert.Equal([new PaymentTaken(_order, cents)], await app.SentAsync<PaymentTaken>());
        Assert.Equal(1, await app.CountSentAsync());
    }

    [Fact]
    public async Task An_order_over_the_limit_is_declined_and_nothing_is_taken()
    {
        await using var app = postgres.NewApp();

        await app.HandleAsync(Placed(FakePaymentProvider.CardLimitCents + 1));

        Assert.Equal([(Decline, 100_001)], await app.BooksAsync(_order));
        Assert.Equal(PaymentStatus.Declined, (await app.PaymentAsync(_order))!.Status);
        Assert.Equal([new PaymentDeclined(_order, "over the card's limit of 1,000.00")], await app.SentAsync<PaymentDeclined>());
        Assert.Equal(1, await app.CountSentAsync());
    }

    [Fact]
    public async Task A_message_that_comes_twenty_times_at_once_is_paid_once()
    {
        await using var app = postgres.NewApp();
        var message = Guid.NewGuid();

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => app.HandleAsync(Placed(), message)));

        Assert.Single(results, InboxResult.Handled);
        Assert.Equal([(Charge, 3150)], await app.BooksAsync(_order));
        Assert.Single(await app.SentAsync<PaymentTaken>());
    }

    /// <summary>
    /// The one step a database transaction can't cover: the provider has the money, and the service dies before it saves
    /// that. The message comes again, and only the key keeps the customer from paying twice.
    /// </summary>
    [Fact]
    public async Task Dying_right_after_the_charge_does_not_charge_twice()
    {
        await using var app = postgres.NewApp();
        var message = Guid.NewGuid();
        await RefuseAsync(app, "outbox_messages");

        await Assert.ThrowsAnyAsync<Exception>(() => app.HandleAsync(Placed(), message));
        Assert.Equal([(Charge, 3150)], await app.BooksAsync(_order));
        Assert.Null(await app.PaymentAsync(_order));

        await AllowAsync(app, "outbox_messages");
        Assert.Equal(InboxResult.Handled, await app.HandleAsync(Placed(), message));

        Assert.Equal([(Charge, 3150)], await app.BooksAsync(_order));
        Assert.Equal(PaymentStatus.Taken, (await app.PaymentAsync(_order))!.Status);
        Assert.Single(await app.SentAsync<PaymentTaken>());
    }

    [Fact]
    public async Task A_cancelled_order_gets_its_money_back_once()
    {
        await using var app = postgres.NewApp();
        await app.HandleAsync(Placed());
        app.Clock.Advance(TimeSpan.FromSeconds(2));
        var message = Guid.NewGuid();

        await app.HandleAsync(Cancelled(), message);
        await app.HandleAsync(Cancelled(), message);

        Assert.Equal([(Charge, 3150), (Refund, 3150)], await app.BooksAsync(_order));
        var payment = await app.PaymentAsync(_order);
        Assert.Equal((PaymentStatus.Refunded, app.Clock.GetUtcNow()), (payment!.Status, payment.UpdatedAt));
    }

    [Fact]
    public async Task Dying_right_after_the_refund_does_not_refund_twice()
    {
        await using var app = postgres.NewApp();
        await app.HandleAsync(Placed());
        await RefuseAsync(app, "payments");

        await Assert.ThrowsAnyAsync<Exception>(() => app.HandleAsync(Cancelled()));
        await AllowAsync(app, "payments");
        await app.HandleAsync(Cancelled());

        Assert.Equal([(Charge, 3150), (Refund, 3150)], await app.BooksAsync(_order));
        Assert.Equal(PaymentStatus.Refunded, (await app.PaymentAsync(_order))!.Status);
    }

    [Fact]
    public async Task A_declined_order_has_nothing_to_give_back()
    {
        await using var app = postgres.NewApp();
        await app.HandleAsync(Placed(200_000));

        await app.HandleAsync(Cancelled());

        Assert.Equal([(Decline, 200_000)], await app.BooksAsync(_order));
        Assert.Equal(PaymentStatus.Declined, (await app.PaymentAsync(_order))!.Status);
    }

    [Fact]
    public async Task A_cancellation_that_overtakes_the_order_means_nothing_is_taken()
    {
        await using var app = postgres.NewApp();

        await app.HandleAsync(Cancelled());
        await app.HandleAsync(Placed());

        Assert.Empty(await app.BooksAsync(_order));
        Assert.Equal(PaymentStatus.CancelledFirst, (await app.PaymentAsync(_order))!.Status);
        Assert.Equal(0, await app.CountSentAsync());
    }

    /// <summary>
    /// The worst sequence there is. A copy takes the money and is killed. Its message stays locked on the broker for 30
    /// seconds, and meanwhile the order is cancelled, for lack of stock. Nothing in our own database says that money was taken.
    /// </summary>
    [Fact]
    public async Task Money_taken_by_a_killed_copy_goes_back_when_the_cancellation_overtakes_the_retry()
    {
        await using var app = postgres.NewApp();
        await RefuseAsync(app, "outbox_messages");
        await Assert.ThrowsAnyAsync<Exception>(() => app.HandleAsync(Placed()));
        await AllowAsync(app, "outbox_messages");

        await app.HandleAsync(Cancelled());
        await app.HandleAsync(Placed());

        Assert.Equal([(Charge, 3150), (Refund, 3150)], await app.BooksAsync(_order));
        Assert.Equal(0, await app.CountSentAsync());
    }

    [Fact]
    public async Task The_provider_answers_a_repeated_key_as_the_first_time_and_refuses_it_for_another_charge()
    {
        await using var app = postgres.NewApp();
        var other = Guid.NewGuid();

        Assert.Null((await app.Provider.ChargeAsync("a", _order, 500, Cancel)).DeclineReason);
        Assert.Null((await app.Provider.ChargeAsync("a", _order, 500, Cancel)).DeclineReason);
        Assert.NotNull((await app.Provider.ChargeAsync("b", _order, 200_000, Cancel)).DeclineReason);
        Assert.NotNull((await app.Provider.ChargeAsync("b", _order, 200_000, Cancel)).DeclineReason);
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.Provider.ChargeAsync("a", _order, 501, Cancel));
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.Provider.ChargeAsync("a", other, 500, Cancel));

        Assert.Equal([(Charge, 500), (Decline, 200_000)], await app.BooksAsync(_order));
        Assert.Empty(await app.BooksAsync(other));
    }

    /// <summary>What a provider without keys would do, and so what the key is for.</summary>
    [Fact]
    public async Task Without_a_key_the_provider_takes_the_money_every_time_and_a_refund_gives_all_of_it_back()
    {
        await using var app = postgres.NewApp();

        await app.Provider.ChargeAsync(null, _order, 500, Cancel);
        await app.Provider.ChargeAsync(null, _order, 500, Cancel);
        Assert.Equal([(Charge, 500), (Charge, 500)], await app.BooksAsync(_order));

        await app.Provider.RefundAsync(_order, Cancel);
        await app.Provider.RefundAsync(_order, Cancel);
        Assert.Equal([(Charge, 500), (Charge, 500), (Refund, 500), (Refund, 500)], await app.BooksAsync(_order));
    }

    [Fact]
    public async Task A_payment_can_be_looked_up_by_its_order()
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();
        await app.HandleAsync(Placed());

        using var json = JsonDocument.Parse(await client.GetStringAsync($"/payments/{_order}", Cancel));
        Assert.Equal("taken", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(3150, json.RootElement.GetProperty("amountCents").GetInt64());

        using var missing = await client.GetAsync($"/payments/{Guid.NewGuid()}", Cancel);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    /// <summary>Makes the last step of the transaction fail, after the provider has done its part.</summary>
    private static async Task RefuseAsync(PaymentsApp app, string table)
    {
        await using var db = app.Db();
#pragma warning disable EF1002 // The table names are in this file.
        await db.Database.ExecuteSqlRawAsync($"ALTER TABLE {table} ADD CONSTRAINT refuse CHECK (false) NOT VALID", Cancel);
    }

    private static async Task AllowAsync(PaymentsApp app, string table)
    {
        await using var db = app.Db();
        await db.Database.ExecuteSqlRawAsync($"ALTER TABLE {table} DROP CONSTRAINT refuse", Cancel);
#pragma warning restore EF1002
    }
}
