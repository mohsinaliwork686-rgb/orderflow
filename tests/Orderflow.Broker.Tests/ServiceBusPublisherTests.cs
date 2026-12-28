using Azure.Messaging.ServiceBus;

using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Networks;

using Orderflow.Messaging;
using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Outbox;

using Testcontainers.MsSql;
using Testcontainers.ServiceBus;

[assembly: AssemblyFixture(typeof(Orderflow.Broker.Tests.EmulatorFixture))]

namespace Orderflow.Broker.Tests;

/// <summary>Microsoft's Service Bus emulator, with the same topics as compose.yaml.</summary>
public sealed class EmulatorFixture : IAsyncLifetime
{
    private const string SqlServer = "servicebus-sql";

    private readonly INetwork _network;
    private readonly MsSqlContainer _sql;
    private readonly ServiceBusContainer _emulator;

    /// <summary>The same two images as compose.yaml. Left alone, Testcontainers would download another SQL Server, 2 GB of it.</summary>
    public EmulatorFixture()
    {
        _network = new NetworkBuilder().Build();
        _sql = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
            .WithNetwork(_network)
            .WithNetworkAliases(SqlServer)
            .WithEnvironment("MSSQL_MEMORY_LIMIT_MB", "1024")
            .Build();
        _emulator = new ServiceBusBuilder("mcr.microsoft.com/azure-messaging/servicebus-emulator:2.0.1")
            .WithAcceptLicenseAgreement(true)
            .WithMsSqlContainer(_network, _sql, SqlServer)
            .WithConfig(Path.Combine(AppContext.BaseDirectory, "config.json"))
            .Build();
    }

    public ServiceBusClient Client { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await _emulator.StartAsync();
        Client = new ServiceBusClient(_emulator.GetConnectionString());
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await _emulator.DisposeAsync();
        await _sql.DisposeAsync();
        await _network.DisposeAsync();
    }
}

public sealed class ServiceBusPublisherTests(EmulatorFixture emulator)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static OutboxMessage NewMessage(int items = 1) => OutboxMessage.From(
        new OrderPlaced(Guid.NewGuid(), 1250, [.. Enumerable.Range(0, items).Select(i => new OrderedItem($"SKU-{i:D36}", 1))]),
        DateTimeOffset.UtcNow);

    [Fact]
    public async Task Payments_and_stock_each_get_every_message_once_with_its_id_type_and_order()
    {
        // More than one batch can hold, so it has to go out in two. Much more would only show the emulator's throttling:
        // like Azure's Standard tier, it makes the sender wait 10 seconds after about 1,000 operations in one second.
        List<OutboxMessage> messages = [NewMessage(), .. Enumerable.Range(0, 100).Select(_ => NewMessage(items: 50)), NewMessage()];
        Assert.True(messages.Sum(m => m.Body.Length) > 256 * 1024);

        await new ServiceBusPublisher(emulator.Client).PublishAsync(messages, Cancel);

        foreach (var received in await Task.WhenAll(ReceiveAsync("payments", messages.Count), ReceiveAsync("stock", messages.Count)))
        {
            Assert.Equal(messages.Select(m => m.Id.ToString()).Order(), received.Select(m => m.MessageId).Order());
            var last = received.Single(m => m.MessageId == messages[^1].Id.ToString());
            Assert.Equal("order.placed", last.Subject);
            Assert.Equal(messages[^1].OrderId.ToString(), last.CorrelationId);
            Assert.Equal("application/json", last.ContentType);
            Assert.Equal(messages[^1].Body, last.Body.ToString());
        }
    }

    private async Task<List<ServiceBusReceivedMessage>> ReceiveAsync(string subscription, int count)
    {
        await using var receiver = emulator.Client.CreateReceiver(
            Topics.Orders,
            subscription,
            new ServiceBusReceiverOptions { ReceiveMode = ServiceBusReceiveMode.ReceiveAndDelete, PrefetchCount = 100 });
        var received = new List<ServiceBusReceivedMessage>();

        // One more look after the last expected message, to catch any copy too many.
        while (await receiver.ReceiveMessagesAsync(100, TimeSpan.FromSeconds(received.Count < count ? 30 : 2), Cancel) is { Count: > 0 } more)
        {
            received.AddRange(more);
        }

        return received;
    }
}
