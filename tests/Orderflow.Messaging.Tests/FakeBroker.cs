using System.Collections.Concurrent;

using Orderflow.Messaging.Outbox;

namespace Orderflow.Messaging.Tests;

/// <summary>Remembers what was sent, and can be told to be down, or to stop halfway through a send.</summary>
public sealed class FakeBroker : IMessagePublisher
{
    private readonly ConcurrentQueue<Guid> _received = new();

    /// <summary>Runs after the messages have arrived and before the sender hears about it.</summary>
    public Func<Task>? BeforeAnswering { get; set; }

    public bool Down { get; set; }

    public int Calls { get; private set; }

    public IReadOnlyList<Guid> Received => [.. _received];

    public async Task PublishAsync(IReadOnlyList<OutboxMessage> messages, CancellationToken cancellationToken)
    {
        Calls++;
        if (Down)
        {
            throw new InvalidOperationException("The broker is down.");
        }

        foreach (var message in messages)
        {
            _received.Enqueue(message.Id);
        }

        if (BeforeAnswering is { } wait)
        {
            await wait();
        }
    }
}
