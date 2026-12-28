using Microsoft.EntityFrameworkCore;

using Npgsql;

using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Outbox;

using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(Orderflow.Messaging.Tests.PostgresFixture))]

namespace Orderflow.Messaging.Tests;

/// <summary>One real PostgreSQL for the whole run, with a new empty database for each test.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public async ValueTask InitializeAsync() => await _postgres.StartAsync();

    public async ValueTask DisposeAsync() => await _postgres.DisposeAsync();

    public async Task<Contexts> NewDatabaseAsync()
    {
        var name = "test_" + Guid.NewGuid().ToString("N");
        var contexts = new Contexts(new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = name }.ConnectionString);
        await using var db = contexts.CreateDbContext();
        await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        return contexts;
    }
}

/// <summary>The smallest service there can be: an outbox and nothing else.</summary>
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
