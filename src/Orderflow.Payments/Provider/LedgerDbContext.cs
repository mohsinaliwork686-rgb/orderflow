using Microsoft.EntityFrameworkCore;

namespace Orderflow.Payments.Provider;

public enum LedgerEntryKind
{
    Charge,
    Decline,
    Refund,
}

/// <summary>One line in the provider's books. Lines are only ever added.</summary>
public sealed class LedgerEntry
{
    public long Id { get; private set; }

    public Guid OrderId { get; private set; }

    public LedgerEntryKind Kind { get; private set; }

    public long AmountCents { get; private set; }

    public string? IdempotencyKey { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
}

/// <summary>The provider's own database, on its own connection.</summary>
public sealed class LedgerDbContext(DbContextOptions<LedgerDbContext> options) : DbContext(options)
{
    public DbSet<LedgerEntry> Entries => Set<LedgerEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<LedgerEntry>(entry =>
    {
        entry.ToTable("ledger");
        entry.Property(e => e.Id).UseIdentityAlwaysColumn();
        entry.Property(e => e.Kind).HasConversion<string>().HasMaxLength(20);
        entry.Property(e => e.IdempotencyKey).HasMaxLength(255);
        entry.HasIndex(e => e.IdempotencyKey).IsUnique();
        entry.HasIndex(e => e.OrderId);
    });
}
