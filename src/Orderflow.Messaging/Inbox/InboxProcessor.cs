using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Orderflow.Messaging.Outbox;

namespace Orderflow.Messaging.Inbox;

public enum InboxResult
{
    Handled,

    /// <summary>It was handled before, so nothing was done.</summary>
    Repeated,
}

/// <summary>Handles a message once, however often it arrives.</summary>
public sealed class InboxProcessor<TContext>(
    IServiceScopeFactory scopes,
    MessageHandlers handlers,
    OutboxSignal outbox,
    TimeProvider clock,
    IOptions<InboxOptions> options)
    where TContext : DbContext, IInboxContext
{
    /// <summary>If this throws, nothing was saved, and the message can be tried again.</summary>
    public async Task<InboxResult> ProcessAsync(IncomingMessage incoming, CancellationToken cancellationToken)
    {
        var message = handlers.Read(incoming);

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // One message at a time for each order, across all copies of this service. Otherwise the two answers to an order,
        // arriving together, would each find the other one missing, and nobody would confirm it. PostgreSQL lets go of
        // the lock when the transaction ends, also when that is because this process died.
        await db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({message.OrderId.ToString()}, 0))", cancellationToken);

        var isNew = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO inbox_messages (id, type, handled_at) VALUES ({incoming.Id}, {incoming.Type}, {clock.GetUtcNow()})
            ON CONFLICT (id) DO NOTHING
            """,
            cancellationToken);
        if (isNew == 0 && options.Value.DropRepeats)
        {
            return InboxResult.Repeated;
        }

        await message.HandleAsync(scope.ServiceProvider, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(CancellationToken.None);

        outbox.Wake();
        return InboxResult.Handled;
    }

    /// <summary>Forgets messages that were handled long enough ago, and returns how many.</summary>
    public async Task<int> DeleteOldAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var before = clock.GetUtcNow() - options.Value.KeepFor;
        return await scope.ServiceProvider.GetRequiredService<TContext>().Inbox
            .Where(m => m.HandledAt < before)
            .ExecuteDeleteAsync(cancellationToken);
    }
}
