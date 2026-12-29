using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Inbox;
using Orderflow.Stock.Data;

namespace Orderflow.Stock.Handlers;

public sealed class ReleaseStock(StockDbContext db, TimeProvider clock) : IMessageHandler<OrderCancelled>
{
    public async Task HandleAsync(OrderCancelled message, CancellationToken cancellationToken)
    {
        switch (await db.Reservations.FindAsync([message.OrderId], cancellationToken))
        {
            case null:
                // order.placed hasn't been handled here yet. This is how it will know.
                db.Reservations.Add(Reservation.CancelledFirst(message.OrderId, clock.GetUtcNow()));
                break;
            case { Status: ReservationStatus.Reserved } reservation:
                var items = await db.LockItemsAsync([.. reservation.Lines.Select(line => line.Sku)], cancellationToken);
                foreach (var line in reservation.Lines)
                {
                    items[line.Sku].Available += line.Quantity;
                }

                reservation.MarkReleased(clock.GetUtcNow());
                break;
        }
    }
}
