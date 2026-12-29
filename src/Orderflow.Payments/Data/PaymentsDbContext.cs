using Microsoft.EntityFrameworkCore;

using Orderflow.Messaging.Inbox;
using Orderflow.Messaging.Outbox;

namespace Orderflow.Payments.Data;

public sealed class PaymentsDbContext(DbContextOptions<PaymentsDbContext> options) : DbContext(options), IInboxContext, IOutboxContext
{
    public DbSet<Payment> Payments => Set<Payment>();

    public DbSet<InboxMessage> Inbox => Set<InboxMessage>();

    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddInbox().AddOutbox();

        modelBuilder.Entity<Payment>(payment =>
        {
            // One payment for each order. The inbox already sees to that; this is the last word.
            payment.HasKey(p => p.OrderId);
            payment.Property(p => p.OrderId).ValueGeneratedNever();
            payment.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            payment.Property(p => p.Reason).HasMaxLength(500);
        });
    }
}
