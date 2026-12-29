using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Inbox;
using Orderflow.Messaging.Outbox;
using Orderflow.Stock.Data;

namespace Orderflow.Stock.Handlers;

/// <summary>Takes everything on the order from the shelf, or nothing.</summary>
public sealed class ReserveStock(StockDbContext db, TimeProvider clock) : IMessageHandler<OrderPlaced>
{
    public async Task HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
    {
        if (await db.Reservations.FindAsync([message.OrderId], cancellationToken) is { Status: ReservationStatus.CancelledFirst })
        {
            // order.cancelled overtook this message, and nobody is waiting for an answer any more.
            return;
        }

        var items = await db.LockItemsAsync([.. message.Items.Select(line => line.Sku)], cancellationToken);
        var missing = message.Items
            .Select(line => (line.Sku, Wanted: line.Quantity, Left: items.GetValueOrDefault(line.Sku)?.Available ?? 0))
            .Where(line => line.Left < line.Wanted)
            .Select(line => $"{line.Sku} ({line.Wanted} wanted, {line.Left} left)")
            .ToList();

        var now = clock.GetUtcNow();
        if (missing.Count > 0)
        {
            var reason = $"not enough of {string.Join(", ", missing)}";
            db.Reservations.Add(Reservation.Rejected(message.OrderId, reason, now));
            db.Outbox.Add(OutboxMessage.From(new StockRejected(message.OrderId, reason), now));
            return;
        }

        foreach (var line in message.Items)
        {
            items[line.Sku].Available -= line.Quantity;
        }

        db.Reservations.Add(Reservation.Reserved(message.OrderId, message.Items.Select(line => new ReservedLine(line.Sku, line.Quantity)), now));
        db.Outbox.Add(OutboxMessage.From(new StockReserved(message.OrderId), now));
    }
}
