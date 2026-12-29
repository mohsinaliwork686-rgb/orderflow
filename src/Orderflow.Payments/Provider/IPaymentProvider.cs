namespace Orderflow.Payments.Provider;

/// <summary>
/// The company that moves the money. It isn't part of our database transaction, and what it did stays done when that
/// transaction is rolled back.
/// </summary>
public interface IPaymentProvider
{
    /// <summary>With a key it has seen before, the provider gives its first answer again and takes nothing more.</summary>
    Task<ChargeAnswer> ChargeAsync(string? idempotencyKey, Guid orderId, long amountCents, CancellationToken cancellationToken);

    /// <summary>Gives back everything that was taken for this order and not given back yet, which can be nothing.</summary>
    Task RefundAsync(Guid orderId, CancellationToken cancellationToken);
}

/// <param name="DeclineReason">Null when the money was taken.</param>
public sealed record ChargeAnswer(string? DeclineReason);
