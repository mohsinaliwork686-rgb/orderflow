using Microsoft.Extensions.Options;

using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Inbox;
using Orderflow.Messaging.Outbox;
using Orderflow.Payments.Data;
using Orderflow.Payments.Provider;

namespace Orderflow.Payments.Handlers;

public sealed class TakePayment(PaymentsDbContext db, IPaymentProvider provider, TimeProvider clock, IOptions<ProviderOptions> options)
    : IMessageHandler<OrderPlaced>
{
    public async Task HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
    {
        if (await db.Payments.FindAsync([message.OrderId], cancellationToken) is { Status: PaymentStatus.CancelledFirst })
        {
            // order.cancelled overtook this message. That can be because an earlier try at this one took the money and
            // died before it could save that, so whatever was taken goes back.
            await provider.RefundAsync(message.OrderId, cancellationToken);
            return;
        }

        // If this process dies after the charge and before the save, the message comes again, and the same key gets the
        // same answer without a second charge.
        var key = options.Value.SendKey ? message.OrderId.ToString() : null;
        var answer = await provider.ChargeAsync(key, message.OrderId, message.TotalCents, cancellationToken);

        var now = clock.GetUtcNow();
        if (answer.DeclineReason is { } reason)
        {
            db.Payments.Add(Payment.Declined(message.OrderId, message.TotalCents, reason, now));
            db.Outbox.Add(OutboxMessage.From(new PaymentDeclined(message.OrderId, reason), now));
        }
        else
        {
            db.Payments.Add(Payment.Taken(message.OrderId, message.TotalCents, now));
            db.Outbox.Add(OutboxMessage.From(new PaymentTaken(message.OrderId, message.TotalCents), now));
        }
    }
}
