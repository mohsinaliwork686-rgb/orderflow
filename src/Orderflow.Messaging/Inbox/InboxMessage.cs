using Microsoft.EntityFrameworkCore;

namespace Orderflow.Messaging.Inbox;

/// <summary>The id of a message that was handled. It is saved in the same transaction as what the message changed.</summary>
public sealed class InboxMessage
{
    public Guid Id { get; private set; }

    public string Type { get; private set; } = "";

    public DateTimeOffset HandledAt { get; private set; }
}

/// <summary>A service's database context that has an inbox in it.</summary>
public interface IInboxContext
{
    DbSet<InboxMessage> Inbox { get; }
}

public static class InboxModel
{
    public const string Table = "inbox_messages";

    public static ModelBuilder AddInbox(this ModelBuilder model)
    {
        model.Entity<InboxMessage>(message =>
        {
            message.ToTable(Table);
            message.Property(m => m.Id).ValueGeneratedNever();
            message.Property(m => m.Type).HasMaxLength(100);
            message.HasIndex(m => m.HandledAt);
        });
        return model;
    }
}
