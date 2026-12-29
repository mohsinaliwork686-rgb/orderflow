using Azure.Messaging.ServiceBus;

using Orderflow.Messaging;
using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Outbox;

namespace Orderflow.Broker.Tests;

[Collection(EmulatorFixture.OneAtATime)]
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
