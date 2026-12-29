using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Orderflow.Messaging;
using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Inbox;
using Orderflow.Messaging.Outbox;

using Xunit;

namespace Orderflow.Testing;

public sealed class Note
{
    public long Id { get; init; }

    public required Guid OrderId { get; init; }

    public required string Text { get; init; }
}

public sealed class NotesContext(DbContextOptions<NotesContext> options) : DbContext(options), IInboxContext, IOutboxContext
{
    public DbSet<Note> Notes => Set<Note>();

    public DbSet<InboxMessage> Inbox => Set<InboxMessage>();

    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddInbox().AddOutbox();
}

/// <summary>What happens halfway through handling a message about an order. Nothing, unless a test says otherwise.</summary>
public sealed class Trouble
{
    public Func<Guid, CancellationToken, Task> Halfway { get; set; } = (_, _) => Task.CompletedTask;
}

public sealed class WriteNote(NotesContext db, Trouble trouble) : IMessageHandler<PaymentTaken>, IMessageHandler<StockReserved>
{
    public Task HandleAsync(PaymentTaken message, CancellationToken cancellationToken) => WriteAsync(message.OrderId, "paid", cancellationToken);

    public Task HandleAsync(StockReserved message, CancellationToken cancellationToken) => WriteAsync(message.OrderId, "reserved", cancellationToken);

    private async Task WriteAsync(Guid orderId, string text, CancellationToken cancellationToken)
    {
        db.Notes.Add(new Note { OrderId = orderId, Text = text });
        await trouble.Halfway(orderId, cancellationToken);
        db.Outbox.Add(OutboxMessage.From(new OrderCancelled(orderId, text), DateTimeOffset.UtcNow));
    }
}

/// <summary>The smallest service there can be: it writes a note for each message, and sends one of its own.</summary>
public sealed class NotesService(IHost host) : IAsyncDisposable
{
    public Trouble Trouble { get; } = host.Services.GetRequiredService<Trouble>();

    public InboxProcessor<NotesContext> Inbox => host.Services.GetRequiredService<InboxProcessor<NotesContext>>();

    /// <param name="change">Replaces parts of the service. Its worker only runs if this sets Inbox:Enabled, and after StartAsync.</param>
    public static async Task<NotesService> NewAsync(string connectionString, Action<HostApplicationBuilder>? change = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Logging.SetMinimumLevel(LogLevel.None);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Notes"] = connectionString,
            ["Outbox:Enabled"] = "false",
            ["Inbox:Enabled"] = "false",
        });
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<Trouble>();
        builder.Services.AddDatabase<NotesContext>("Notes");
        change?.Invoke(builder);
        builder.Services.AddOutbox<NotesContext>(builder.Configuration);
        builder.Services.AddInbox<NotesContext>(builder.Configuration, "orders", inbox => inbox
            .Handle<PaymentTaken, WriteNote>()
            .Handle<StockReserved, WriteNote>());

        var service = new NotesService(builder.Build());
        await using var db = service.Db();
        await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        return service;
    }

    public NotesContext Db() => host.Services.GetRequiredService<IDbContextFactory<NotesContext>>().CreateDbContext();

    public async Task<List<string>> NotesAsync(Guid orderId)
    {
        await using var db = Db();
        return await db.Notes.Where(n => n.OrderId == orderId).OrderBy(n => n.Id).Select(n => n.Text)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    public Task StartAsync() => host.StartAsync(TestContext.Current.CancellationToken);

    public Task StopAsync() => host.StopAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        await host.StopAsync();
        await ((IAsyncDisposable)host).DisposeAsync();
    }
}
