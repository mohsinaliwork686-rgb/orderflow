using System.Text.Json;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Inbox;
using Orderflow.Messaging.Outbox;

using Xunit;

namespace Orderflow.Testing;

/// <summary>
/// A whole service, started as in production except for the broker: there is none. The test hands over the messages, and
/// reads the answers from the outbox.
/// </summary>
/// <param name="databases">The name of each connection string, and its value.</param>
public class ServiceApp<TProgram, TContext>(params (string Name, string ConnectionString)[] databases) : WebApplicationFactory<TProgram>
    where TProgram : class
    where TContext : DbContext, IInboxContext, IOutboxContext
{
    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));

    public TContext Db() => Services.GetRequiredService<IDbContextFactory<TContext>>().CreateDbContext();

    /// <summary>Hands a message to the service. Give the same id again for a copy of the same message.</summary>
    public Task<InboxResult> HandleAsync<TMessage>(TMessage message, Guid? id = null)
        where TMessage : class, IMessage =>
        Services.GetRequiredService<InboxProcessor<TContext>>().ProcessAsync(
            new IncomingMessage(id ?? Guid.NewGuid(), TMessage.Type, JsonSerializer.Serialize(message, MessageJson.Options)),
            TestContext.Current.CancellationToken);

    /// <summary>All messages of one type that the service has sent or is about to send, in that sequence.</summary>
    public async Task<List<TMessage>> SentAsync<TMessage>()
        where TMessage : class, IMessage
    {
        var (topic, type) = (TMessage.Topic, TMessage.Type);
        await using var db = Db();
        var bodies = await db.Outbox
            .Where(m => m.Topic == topic && m.Type == type)
            .OrderBy(m => m.Sequence)
            .Select(m => m.Body)
            .ToListAsync(TestContext.Current.CancellationToken);
        return bodies.ConvertAll(body => JsonSerializer.Deserialize<TMessage>(body, MessageJson.Options)!);
    }

    public async Task<int> CountSentAsync()
    {
        await using var db = Db();
        return await db.Outbox.CountAsync(TestContext.Current.CancellationToken);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        foreach (var (name, connectionString) in databases)
        {
            builder.UseSetting($"ConnectionStrings:{name}", connectionString);
        }

        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Outbox:Enabled", "false");
        builder.UseSetting("Inbox:Enabled", "false");
        builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(Clock));
    }
}
