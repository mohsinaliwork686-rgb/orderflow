namespace Orderflow.Payments.Data;

public enum PaymentStatus
{
    Taken,
    Declined,
    Refunded,

    /// <summary>The order was cancelled before its payment was handled. If order.placed still arrives, nothing is taken.</summary>
    CancelledFirst,
}

/// <summary>What this service knows about the payment of one order.</summary>
public sealed class Payment
{
    public Guid OrderId { get; private set; }

    public PaymentStatus Status { get; private set; }

    public long AmountCents { get; private set; }

    /// <summary>Why it was declined.</summary>
    public string? Reason { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static Payment Taken(Guid orderId, long amountCents, DateTimeOffset now) =>
        new() { OrderId = orderId, Status = PaymentStatus.Taken, AmountCents = amountCents, UpdatedAt = now };

    public static Payment Declined(Guid orderId, long amountCents, string reason, DateTimeOffset now) =>
        new() { OrderId = orderId, Status = PaymentStatus.Declined, AmountCents = amountCents, Reason = reason, UpdatedAt = now };

    public static Payment CancelledFirst(Guid orderId, DateTimeOffset now) =>
        new() { OrderId = orderId, Status = PaymentStatus.CancelledFirst, UpdatedAt = now };

    public void MarkRefunded(DateTimeOffset now) => (Status, UpdatedAt) = (PaymentStatus.Refunded, now);
}
