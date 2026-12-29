using System.Net.Http.Json;

using Microsoft.EntityFrameworkCore;

using Npgsql;

using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Inbox;
using Orderflow.Stock.Data;
using Orderflow.Testing;

namespace Orderflow.Stock.Tests;

public sealed class StockTests(PostgresFixture postgres)
{
    private readonly Guid _order = Guid.NewGuid();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static OrderPlaced Placed(Guid order, params OrderedItem[] items) => new(order, 1, items);

    [Fact]
    public async Task What_was_ordered_is_put_aside_and_the_answer_goes_out()
    {
        await using var app = postgres.NewApp();

        await app.HandleAsync(Placed(_order, new("MUG-BLUE", 2), new("TEA-GREEN", 1)));

        Assert.Equal((998, 999, 1000), (await app.AvailableAsync("MUG-BLUE"), await app.AvailableAsync("TEA-GREEN"), await app.AvailableAsync("MUG-WHITE")));
        var reservation = await app.ReservationAsync(_order);
        Assert.Equal((ReservationStatus.Reserved, app.Clock.GetUtcNow()), (reservation.Status, reservation.UpdatedAt));
        Assert.Equal([("MUG-BLUE", 2), ("TEA-GREEN", 1)], reservation.Lines.Select(l => (l.Sku, l.Quantity)).Order());
        Assert.Equal([new StockReserved(_order)], await app.SentAsync<StockReserved>());
        Assert.Equal(1, await app.CountSentAsync());
    }

    [Fact]
    public async Task If_one_product_is_short_nothing_is_taken_and_the_answer_says_which()
    {
        await using var app = postgres.NewApp();

        await app.HandleAsync(Placed(_order, new("GRINDER-HAND", 6), new("MUG-BLUE", 2), new("NOT-SOLD-HERE", 1)));

        Assert.Equal((5, 1000), (await app.AvailableAsync("GRINDER-HAND"), await app.AvailableAsync("MUG-BLUE")));
        Assert.Equal(ReservationStatus.Rejected, (await app.ReservationAsync(_order)).Status);
        Assert.Equal(
            [new StockRejected(_order, "not enough of GRINDER-HAND (6 wanted, 5 left), NOT-SOLD-HERE (1 wanted, 0 left)")],
            await app.SentAsync<StockRejected>());
        Assert.Equal(1, await app.CountSentAsync());
    }

    [Fact]
    public async Task The_very_last_one_can_be_sold()
    {
        await using var app = postgres.NewApp();

        await app.HandleAsync(Placed(_order, new OrderedItem("GRINDER-HAND", 5)));

        Assert.Equal(0, await app.AvailableAsync("GRINDER-HAND"));
        Assert.Single(await app.SentAsync<StockReserved>());
    }

    [Fact]
    public async Task Thirty_orders_at_once_for_the_last_five_sell_five()
    {
        await using var app = postgres.NewApp();

        await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => app.HandleAsync(Placed(Guid.NewGuid(), new OrderedItem("GRINDER-HAND", 1)))));

        Assert.Equal(0, await app.AvailableAsync("GRINDER-HAND"));
        Assert.Equal(5, (await app.SentAsync<StockReserved>()).Count);
        Assert.Equal(25, (await app.SentAsync<StockRejected>()).Count);
    }

    /// <summary>One wants mugs and then tea, the other tea and then mugs. PostgreSQL would have to stop one of them.</summary>
    [Fact]
    public async Task Orders_for_the_same_products_in_another_sequence_do_not_block_each_other()
    {
        await using var app = postgres.NewApp();
        OrderedItem mug = new("MUG-BLUE", 1), pot = new("POT-GLASS", 1), tea = new("TEA-GREEN", 1);

        await Task.WhenAll(Enumerable.Range(0, 60).Select(i =>
            app.HandleAsync(i % 2 == 0 ? Placed(Guid.NewGuid(), mug, pot, tea) : Placed(Guid.NewGuid(), tea, pot, mug))));

        Assert.Equal((940, 940), (await app.AvailableAsync("MUG-BLUE"), await app.AvailableAsync("TEA-GREEN")));
    }

    [Fact]
    public async Task A_message_that_comes_twenty_times_at_once_takes_the_stock_once()
    {
        await using var app = postgres.NewApp();
        var message = Guid.NewGuid();

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => app.HandleAsync(Placed(_order, new OrderedItem("MUG-BLUE", 2)), message)));

        Assert.Single(results, InboxResult.Handled);
        Assert.Equal(998, await app.AvailableAsync("MUG-BLUE"));
        Assert.Single(await app.SentAsync<StockReserved>());
    }

    [Fact]
    public async Task A_cancelled_order_gives_its_stock_back_once()
    {
        await using var app = postgres.NewApp();
        await app.HandleAsync(Placed(_order, new("MUG-BLUE", 2), new("TEA-GREEN", 1)));
        app.Clock.Advance(TimeSpan.FromSeconds(2));
        var cancelled = new OrderCancelled(_order, "payment declined");

        await app.HandleAsync(cancelled);
        await app.HandleAsync(cancelled);

        Assert.Equal((1000, 1000), (await app.AvailableAsync("MUG-BLUE"), await app.AvailableAsync("TEA-GREEN")));
        var reservation = await app.ReservationAsync(_order);
        Assert.Equal((ReservationStatus.Released, app.Clock.GetUtcNow()), (reservation.Status, reservation.UpdatedAt));
    }

    [Fact]
    public async Task A_rejected_order_has_nothing_to_give_back()
    {
        await using var app = postgres.NewApp();
        await app.HandleAsync(Placed(_order, new OrderedItem("GRINDER-HAND", 6)));

        await app.HandleAsync(new OrderCancelled(_order, "not enough"));

        Assert.Equal(5, await app.AvailableAsync("GRINDER-HAND"));
        Assert.Equal(ReservationStatus.Rejected, (await app.ReservationAsync(_order)).Status);
    }

    [Fact]
    public async Task A_cancellation_that_overtakes_the_order_means_nothing_is_taken()
    {
        await using var app = postgres.NewApp();

        await app.HandleAsync(new OrderCancelled(_order, "payment declined"));
        await app.HandleAsync(Placed(_order, new OrderedItem("MUG-BLUE", 2)));

        Assert.Equal(1000, await app.AvailableAsync("MUG-BLUE"));
        Assert.Equal(ReservationStatus.CancelledFirst, (await app.ReservationAsync(_order)).Status);
        Assert.Equal(0, await app.CountSentAsync());
    }

    [Fact]
    public async Task The_database_itself_refuses_to_go_below_zero()
    {
        await using var app = postgres.NewApp();

        var error = await Assert.ThrowsAsync<PostgresException>(() => app.SetAvailableAsync("MUG-BLUE", -1));

        Assert.Equal("ck_stock_items_available", error.ConstraintName);
    }

    [Fact]
    public async Task The_list_shows_what_is_left_of_each_product()
    {
        await using var app = postgres.NewApp();
        using var client = app.CreateClient();
        await app.HandleAsync(Placed(_order, new OrderedItem("GRINDER-HAND", 2)));

        var items = await client.GetFromJsonAsync<List<StockItem>>("/stock", Cancel);

        Assert.Equal(12, items!.Count);
        Assert.Equal(3, items.Single(i => i.Sku == "GRINDER-HAND").Available);
    }
}
