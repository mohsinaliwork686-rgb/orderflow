using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Orderflow.Payments.Provider;

/// <summary>Behaves like a real provider where it matters here: books of its own, and a key that makes a repeat safe.</summary>
public sealed class FakePaymentProvider(IDbContextFactory<LedgerDbContext> ledgers, TimeProvider clock, IOptions<ProviderOptions> options)
    : IPaymentProvider
{
    /// <summary>The one rule for saying no: the made-up card has a limit of 1,000.00.</summary>
    public const long CardLimitCents = 100_000;

    public async Task<ChargeAnswer> ChargeAsync(string? idempotencyKey, Guid orderId, long amountCents, CancellationToken cancellationToken)
    {
        await TravelAsync(cancellationToken);
        await using var ledger = await ledgers.CreateDbContextAsync(cancellationToken);
        var kind = amountCents > CardLimitCents ? LedgerEntryKind.Decline : LedgerEntryKind.Charge;
        var added = await AddAsync(ledger, kind, idempotencyKey, orderId, amountCents, cancellationToken);
        if (added == 0)
        {
            var first = await ledger.Entries.AsNoTracking().SingleAsync(e => e.IdempotencyKey == idempotencyKey, cancellationToken);
            if (first.OrderId != orderId || first.AmountCents != amountCents)
            {
                throw new InvalidOperationException($"The key {idempotencyKey} was already used for a different charge.");
            }

            kind = first.Kind;
        }

        await TravelAsync(cancellationToken);
        return new(kind == LedgerEntryKind.Decline ? $"over the card's limit of {CardLimitCents / 100:N0}.00" : null);
    }

    public async Task RefundAsync(Guid orderId, CancellationToken cancellationToken)
    {
        await TravelAsync(cancellationToken);
        await using var ledger = await ledgers.CreateDbContextAsync(cancellationToken);
        var charges = await ledger.Entries.AsNoTracking()
            .Where(e => e.OrderId == orderId && e.Kind == LedgerEntryKind.Charge)
            .ToListAsync(cancellationToken);
        foreach (var charge in charges)
        {
            await AddAsync(ledger, LedgerEntryKind.Refund, $"refund-{charge.Id}", orderId, charge.AmountCents, cancellationToken);
        }

        await TravelAsync(cancellationToken);
    }

    /// <summary>Half the answer time on the way there and half on the way back. In the second half, the money has already moved.</summary>
    private Task TravelAsync(CancellationToken cancellationToken) => Task.Delay(options.Value.AnswerTime / 2, clock, cancellationToken);

    private Task<int> AddAsync(
        LedgerDbContext ledger, LedgerEntryKind kind, string? key, Guid orderId, long amountCents, CancellationToken cancellationToken) =>
        ledger.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO ledger (order_id, kind, amount_cents, idempotency_key, created_at)
            VALUES ({orderId}, {kind.ToString()}, {amountCents}, {key}, {clock.GetUtcNow()})
            ON CONFLICT (idempotency_key) DO NOTHING
            """,
            cancellationToken);
}
