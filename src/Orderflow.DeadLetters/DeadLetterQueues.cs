using Azure.Messaging.ServiceBus;

using Orderflow.Messaging.Contracts;

namespace Orderflow.DeadLetters;

/// <summary>A message a service gave up on.</summary>
/// <param name="Reason">"failed", "unreadable", or what the broker says when it gave up by itself.</param>
public sealed record DeadLetter(
    Subscription Subscription,
    long Number,
    string Type,
    string OrderId,
    string Reason,
    string Error,
    DateTimeOffset SentAt,
    string Body);

/// <summary>Reads the dead-letter queue of every subscription, and sends messages again.</summary>
public sealed class DeadLetterQueues(ServiceBusClient client)
{
    /// <summary>The page shows this many of each queue. The rest follow once these are dealt with.</summary>
    public const int MostPerQueue = 100;

    private static readonly ServiceBusReceiverOptions _deadLetters = new() { SubQueue = SubQueue.DeadLetter };

    /// <summary>Only looks, so it takes nothing from anyone.</summary>
    public async Task<IReadOnlyList<DeadLetter>> ListAsync(CancellationToken cancellationToken)
    {
        var queues = await Task.WhenAll(Subscription.All.Select(async subscription =>
        {
            await using var receiver = client.CreateReceiver(subscription.Topic, subscription.Service, _deadLetters);
            var messages = await receiver.PeekMessagesAsync(MostPerQueue, cancellationToken: cancellationToken);
            return messages.Select(message => new DeadLetter(
                subscription,
                message.SequenceNumber,
                message.Subject ?? "",
                message.CorrelationId ?? "",
                message.DeadLetterReason ?? "",
                message.DeadLetterErrorDescription ?? "",
                message.EnqueuedTime,
                message.Body.ToString()));
        }));
        return [.. queues.SelectMany(queue => queue)];
    }

    /// <summary>
    /// Sends one message again, or all in this queue if <paramref name="number"/> is null, and returns how many. A copy
    /// goes to every service that reads the topic, with the id it had before. The ones that handled it already drop it.
    /// </summary>
    public async Task<int> SendAgainAsync(Subscription subscription, long? number, CancellationToken cancellationToken)
    {
        await using var receiver = client.CreateReceiver(subscription.Topic, subscription.Service, _deadLetters);
        await using var sender = client.CreateSender(subscription.Topic);
        var others = new List<ServiceBusReceivedMessage>();
        var sent = new HashSet<string>();
        var notDeleted = new HashSet<long>();
        try
        {
            // A queue can't be asked for one message, so the ones in front of it are held for a moment and then let go.
            while (await receiver.ReceiveMessagesAsync(MostPerQueue, TimeSpan.FromSeconds(2), cancellationToken) is { Count: > 0 } batch)
            {
                foreach (var message in batch)
                {
                    // Sent a moment ago, but the broker had taken its lock back before it was deleted. This is the second try.
                    if (notDeleted.Remove(message.SequenceNumber))
                    {
                        await UnlessLockLostAsync(receiver.CompleteMessageAsync(message, CancellationToken.None));
                        continue;
                    }

                    // A message that nobody can read is back here a moment after it was sent. Once is enough.
                    if ((number is not null && message.SequenceNumber != number) || !sent.Add(message.MessageId))
                    {
                        others.Add(message);
                        continue;
                    }

                    // Send first, then delete. If this stops in between, the message is sent twice, and not lost.
                    await sender.SendMessageAsync(new ServiceBusMessage(message), cancellationToken);
                    if (!await UnlessLockLostAsync(receiver.CompleteMessageAsync(message, CancellationToken.None)))
                    {
                        notDeleted.Add(message.SequenceNumber);
                    }
                }

                if (number is not null && sent.Count > 0 && notDeleted.Count == 0)
                {
                    break;
                }
            }
        }
        finally
        {
            foreach (var message in others)
            {
                await UnlessLockLostAsync(receiver.AbandonMessageAsync(message, cancellationToken: CancellationToken.None));
            }
        }

        return sent.Count;
    }

    /// <summary>
    /// The broker takes its lock back after 30 seconds, or when it moves the queue to another machine. If that happens twice,
    /// the message stays on the page, although it was sent. That does no harm: if it is sent once more, the copy is dropped.
    /// </summary>
    /// <returns>False if the lock was lost.</returns>
    private static async Task<bool> UnlessLockLostAsync(Task settling)
    {
        try
        {
            await settling;
            return true;
        }
        catch (ServiceBusException error) when (error.Reason == ServiceBusFailureReason.MessageLockLost)
        {
            return false;
        }
    }
}
