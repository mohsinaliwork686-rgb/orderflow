using System.Collections.Concurrent;

using Azure.Messaging.ServiceBus;

using Orderflow.Messaging.Outbox;

namespace Orderflow.Messaging;

/// <summary>Sends outbox messages to their topics, as many at a time as fit.</summary>
public sealed class ServiceBusPublisher(ServiceBusClient client) : IMessagePublisher
{
    // A sender is meant to be kept and shared. They all use the client's one connection and close with it.
    private readonly ConcurrentDictionary<string, ServiceBusSender> _senders = new();

    public async Task PublishAsync(IReadOnlyList<OutboxMessage> messages, CancellationToken cancellationToken)
    {
        foreach (var topic in messages.GroupBy(m => m.Topic))
        {
            var sender = _senders.GetOrAdd(topic.Key, client.CreateSender);
            var waiting = new Queue<OutboxMessage>(topic);
            while (waiting.Count > 0)
            {
                using var batch = await sender.CreateMessageBatchAsync(cancellationToken);
                while (waiting.TryPeek(out var next) && batch.TryAddMessage(ToServiceBus(next)))
                {
                    waiting.Dequeue();
                }

                if (batch.Count == 0)
                {
                    throw new InvalidOperationException($"Message {waiting.Peek().Id} is too big for the broker, even alone.");
                }

                await sender.SendMessagesAsync(batch, cancellationToken);
            }
        }
    }

    public static ServiceBusMessage ToServiceBus(OutboxMessage message)
    {
        var sent = new ServiceBusMessage(message.Body)
        {
            MessageId = message.Id.ToString(),
            Subject = message.Type,
            CorrelationId = message.OrderId.ToString(),
            ContentType = "application/json",
        };
        if (message.TraceParent is { } trace)
        {
            sent.ApplicationProperties[Tracing.Property] = trace;
        }

        return sent;
    }
}
