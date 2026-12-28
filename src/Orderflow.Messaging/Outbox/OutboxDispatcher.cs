using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Orderflow.Messaging.Outbox;

/// <summary>Sends what is waiting in the outbox, one batch at a time. Any number of copies can run at once.</summary>
public sealed class OutboxDispatcher<TContext>(
    IDbContextFactory<TContext> contexts,
    IMessagePublisher publisher,
    TimeProvider clock,
    IOptions<OutboxOptions> options)
    where TContext : DbContext, IOutboxContext
{
    /// <summary>Sends the oldest unsent messages that no other copy is sending, and returns how many.</summary>
    public async Task<int> SendBatchAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);

        // The transaction stays open while the batch is sent. The row locks keep other copies away, and if this one
        // dies, PostgreSQL drops the locks with the connection, so the messages are free again at once.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var messages = await db.Outbox
            .FromSql($"""
                SELECT * FROM outbox_messages
                WHERE sent_at IS NULL
                ORDER BY sequence
                LIMIT {options.Value.BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);

        if (messages.Count == 0)
        {
            return 0;
        }

        await publisher.PublishAsync(messages, cancellationToken);

        var now = clock.GetUtcNow();
        messages.ForEach(message => message.MarkSent(now));

        // Not cancellable: the messages are out, so a shutdown here should still write that down. If it can't, they are
        // sent again, and the readers drop the copies.
        await db.SaveChangesAsync(CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);
        return messages.Count;
    }

    /// <summary>Deletes messages that were sent long enough ago, and returns how many.</summary>
    public async Task<int> DeleteOldAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var before = clock.GetUtcNow() - options.Value.KeepSentFor;
        return await db.Outbox.Where(m => m.SentAt < before).ExecuteDeleteAsync(cancellationToken);
    }
}
