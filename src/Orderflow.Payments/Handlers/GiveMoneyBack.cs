using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Inbox;
using Orderflow.Payments.Data;
using Orderflow.Payments.Provider;

namespace Orderflow.Payments.Handlers;

public sealed class GiveMoneyBack(PaymentsDbContext db, IPaymentProvider provider, TimeProvider clock) : IMessageHandler<OrderCancelled>
{
    public async Task HandleAsync(OrderCancelled message, CancellationToken cancellationToken)
    {
        switch (await db.Payments.FindAsync([message.OrderId], cancellationToken))
        {
            case null:
                // order.placed hasn't been handled here yet. This is how it will know.
                db.Payments.Add(Payment.CancelledFirst(message.OrderId, clock.GetUtcNow()));
                break;
            case { Status: PaymentStatus.Taken } payment:
                await provider.RefundAsync(message.OrderId, cancellationToken);
                payment.MarkRefunded(clock.GetUtcNow());
                break;
        }
    }
}
