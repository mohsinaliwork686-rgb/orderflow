using System.Text.Json;

using Microsoft.EntityFrameworkCore;

using Orderflow.Messaging.Contracts;

namespace Orderflow.Messaging.Outbox;

/// <summary>
/// A message waiting in the database to be sent. It is added to the same context as the change it tells about, so one
/// SaveChanges saves both or neither.
/// </summary>
public sealed class OutboxMessage
{
    public long Sequence { get; private set; }

    /// <summary>The message's id on the broker. It stays the same if the message is sent twice, which is how a reader can tell.</summary>
    public Guid Id { get; private set; }

    public string Topic { get; private set; } = "";

    public string Type { get; private set; } = "";

    public Guid OrderId { get; private set; }

    public string Body { get; private set; } = "";

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? SentAt { get; private set; }

    /// <summary>The trace that saved this message, so whoever handles it can join the same one.</summary>
    public string? TraceParent { get; private set; }

    public static OutboxMessage From<TMessage>(TMessage message, DateTimeOffset now)
        where TMessage : IMessage => new()
        {
            Id = Guid.CreateVersion7(now),
            Topic = TMessage.Topic,
            Type = TMessage.Type,
            OrderId = message.OrderId,
            Body = JsonSerializer.Serialize(message, MessageJson.Options),
            CreatedAt = now,
            TraceParent = Tracing.Current,
        };

    public void MarkSent(DateTimeOffset now) => SentAt = now;
}

/// <summary>A service's database context that has an outbox in it.</summary>
public interface IOutboxContext
{
    DbSet<OutboxMessage> Outbox { get; }
}

public static class OutboxModel
{
    public const string Table = "outbox_messages";

    public static ModelBuilder AddOutbox(this ModelBuilder model)
    {
        model.Entity<OutboxMessage>(message =>
        {
            message.ToTable(Table);
            message.HasKey(m => m.Sequence);
            message.Property(m => m.Sequence).UseIdentityAlwaysColumn();
            message.Property(m => m.Topic).HasMaxLength(100);
            message.Property(m => m.Type).HasMaxLength(100);
            message.Property(m => m.Body).HasColumnType("jsonb");
            message.Property(m => m.TraceParent).HasMaxLength(55);

            // What the worker asks for on every pass. Sent messages drop out of it, so it stays small.
            message.HasIndex(m => m.Sequence).HasFilter("sent_at IS NULL").HasDatabaseName("ix_outbox_messages_unsent");
        });
        return model;
    }
}
