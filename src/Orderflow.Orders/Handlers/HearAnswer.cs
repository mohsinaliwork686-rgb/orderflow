using Microsoft.EntityFrameworkCore;

using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Inbox;
using Orderflow.Messaging.Outbox;
using Orderflow.Orders.Data;

namespace Orderflow.Orders.Handlers;

/// <summary>Payments and Stock answer in any sequence. The inbox lets in only one answer to an order at a time.</summary>
public sealed class HearAnswer(OrdersDbContext db, TimeProvider clock) :
    IMessageHandler<PaymentTaken>,
    IMessageHandler<PaymentDeclined>,
    IMessageHandler<StockReserved>,
    IMessageHandler<StockRejected>
{
    public async Task HandleAsync(PaymentTaken message, CancellationToken cancellationToken) =>
        (await OrderAsync(message.OrderId, cancellationToken)).PaymentTaken(clock.GetUtcNow());

    public async Task HandleAsync(StockReserved message, CancellationToken cancellationToken) =>
        (await OrderAsync(message.OrderId, cancellationToken)).StockReserved(clock.GetUtcNow());

    public async Task HandleAsync(PaymentDeclined message, CancellationToken cancellationToken)
    {
        var order = await OrderAsync(message.OrderId, cancellationToken);
        if (order.PaymentDeclined(message.Reason, clock.GetUtcNow()))
        {
            TellTheOtherSide(order);
        }
    }

    public async Task HandleAsync(StockRejected message, CancellationToken cancellationToken)
    {
        var order = await OrderAsync(message.OrderId, cancellationToken);
        if (order.StockRejected(message.Reason, clock.GetUtcNow()))
        {
            TellTheOtherSide(order);
        }
    }

    private void TellTheOtherSide(Order order) =>
        db.Outbox.Add(OutboxMessage.From(new OrderCancelled(order.Id, order.CancelReason!), clock.GetUtcNow()));

    private async Task<Order> OrderAsync(Guid id, CancellationToken cancellationToken) =>
        await db.Orders.SingleOrDefaultAsync(o => o.Id == id, cancellationToken)
            ?? throw new InvalidOperationException($"There is no order {id}.");
}
