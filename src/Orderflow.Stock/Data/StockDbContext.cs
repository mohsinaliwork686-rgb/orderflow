using Microsoft.EntityFrameworkCore;

using Orderflow.Messaging.Inbox;
using Orderflow.Messaging.Outbox;

namespace Orderflow.Stock.Data;

public sealed class StockDbContext(DbContextOptions<StockDbContext> options) : DbContext(options), IInboxContext, IOutboxContext
{
    public DbSet<StockItem> Items => Set<StockItem>();

    public DbSet<Reservation> Reservations => Set<Reservation>();

    public DbSet<InboxMessage> Inbox => Set<InboxMessage>();

    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    /// <summary>
    /// Reads these products and keeps them locked until the transaction ends. They are always locked in the same
    /// sequence, so two orders for the same products can't each hold one and wait for the other.
    /// </summary>
    public Task<Dictionary<string, StockItem>> LockItemsAsync(IReadOnlyCollection<string> skus, CancellationToken cancellationToken) => Items
        .FromSql($"SELECT * FROM stock_items WHERE sku = ANY({skus.ToArray()}) ORDER BY sku FOR UPDATE")
        .ToDictionaryAsync(item => item.Sku, cancellationToken);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddInbox().AddOutbox();

        modelBuilder.Entity<StockItem>(item =>
        {
            // The last word on "never below zero", whatever the code does.
            item.ToTable("stock_items", table => table.HasCheckConstraint("ck_stock_items_available", "available >= 0"));
            item.HasKey(i => i.Sku);
            item.Property(i => i.Sku).HasMaxLength(40);
            item.HasData(FirstDelivery.Items);
        });

        modelBuilder.Entity<Reservation>(reservation =>
        {
            // One reservation for each order. The inbox already sees to that; this is the last word.
            reservation.HasKey(r => r.OrderId);
            reservation.Property(r => r.OrderId).ValueGeneratedNever();
            reservation.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
            reservation.Property(r => r.Reason).HasMaxLength(4000);
            reservation.OwnsMany(r => r.Lines, line =>
            {
                line.ToTable("reservation_lines");
                line.WithOwner().HasForeignKey("OrderId");
                line.HasKey("OrderId", nameof(ReservedLine.Sku));
                line.Property(l => l.Sku).HasMaxLength(40);
            });
        });
    }
}
