using Microsoft.EntityFrameworkCore;

using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Outbox;
using Orderflow.Testing;

[assembly: AssemblyFixture(typeof(PostgresFixture))]

namespace Orderflow.Messaging.Tests;

public static class DatabaseSetup
{
    /// <summary>A new empty database, with only an outbox in it.</summary>
    public static async Task<Contexts> NewDatabaseAsync(this PostgresFixture postgres)
    {
        var contexts = new Contexts(postgres.NewDatabase());
        await using var db = contexts.CreateDbContext();
        await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        return contexts;
    }
}

public sealed class OutboxOnlyContext(DbContextOptions<OutboxOnlyContext> options) : DbContext(options), IOutboxContext
{
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddOutbox();
}

public sealed class Contexts(string connectionString) : IDbContextFactory<OutboxOnlyContext>
{
    public OutboxOnlyContext CreateDbContext() => new(new DbContextOptionsBuilder<OutboxOnlyContext>()
        .UseNpgsql(connectionString)
        .UseSnakeCaseNamingConvention()
        .Options);

    /// <summary>Saves this many messages, one after the other, and returns their ids in that sequence.</summary>
    public async Task<List<Guid>> SaveMessagesAsync(int count, DateTimeOffset? now = null)
    {
        await using var db = CreateDbContext();
        var messages = Enumerable.Range(0, count)
            .Select(i => OutboxMessage.From(new OrderPlaced(Guid.NewGuid(), i, []), now ?? DateTimeOffset.UtcNow))
            .ToList();
        foreach (var message in messages)
        {
            db.Outbox.Add(message);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        return messages.ConvertAll(m => m.Id);
    }

    public async Task<int> CountAsync(bool sent)
    {
        await using var db = CreateDbContext();
        return await db.Outbox.CountAsync(m => m.SentAt != null == sent, TestContext.Current.CancellationToken);
    }
}
