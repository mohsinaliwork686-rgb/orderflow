using Microsoft.EntityFrameworkCore;

using Orderflow.Messaging.Inbox;
using Orderflow.Messaging.Outbox;

namespace Orderflow.Orders.Data;

public sealed class OrdersDbContext(DbContextOptions<OrdersDbContext> options) : DbContext(options), IInboxContext, IOutboxContext
{
    public const string IdempotencyIndex = "ix_orders_idempotency_key";

    public DbSet<Order> Orders => Set<Order>();

    public DbSet<Product> Products => Set<Product>();

    public DbSet<InboxMessage> Inbox => Set<InboxMessage>();

    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddInbox().AddOutbox();

        modelBuilder.Entity<Order>(order =>
        {
            order.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
            order.Property(o => o.Payment).HasConversion<string>().HasMaxLength(20).HasDefaultValue(Answer.Waiting);
            order.Property(o => o.Stock).HasConversion<string>().HasMaxLength(20).HasDefaultValue(Answer.Waiting);
            order.Property(o => o.CancelReason).HasMaxLength(4000);
            order.Property(o => o.IdempotencyKey).HasMaxLength(255);
            order.Property(o => o.BasketHash).HasMaxLength(64);

            // The last word on "one key, one order". Looking first can't be: two requests can look at the same time.
            order.HasIndex(o => o.IdempotencyKey).IsUnique().HasDatabaseName(IdempotencyIndex);

            order.OwnsMany(o => o.Lines, line =>
            {
                line.ToTable("order_lines");
                line.WithOwner().HasForeignKey("OrderId");
                line.HasKey("OrderId", nameof(OrderLine.Number));
                line.Property(l => l.Number).ValueGeneratedNever();
                line.Property(l => l.Sku).HasMaxLength(40);
            });
        });

        modelBuilder.Entity<Product>(product =>
        {
            product.HasKey(p => p.Sku);
            product.Property(p => p.Sku).HasMaxLength(40);
            product.Property(p => p.Name).HasMaxLength(200);
            product.HasData(Catalogue.Products);
        });
    }
}
