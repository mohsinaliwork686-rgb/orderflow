using Azure.Messaging.ServiceBus;

using Orderflow.DeadLetters;
using Orderflow.Messaging.Contracts;

namespace Orderflow.Broker.Tests;

/// <summary>A lost lock can't be brought about on the emulator, so here the broker is made up.</summary>
public sealed class LostLockTests
{
    [Theory]
    [InlineData(null, 3)]
    [InlineData(2L, 1)]
    public async Task A_lost_lock_does_not_stop_the_other_messages(long? number, int expected)
    {
        await using var client = new ForgetfulClient();

        var sent = await new DeadLetterQueues(client).SendAgainAsync(new Subscription(Topics.Orders, "stock"), number, TestContext.Current.CancellationToken);

        Assert.Equal(expected, sent);
        Assert.Equal(expected, client.Sent.Count);
    }

    private sealed class ForgetfulClient : ServiceBusClient
    {
        public List<string> Sent { get; } = [];

        public override ServiceBusReceiver CreateReceiver(string topicName, string subscriptionName, ServiceBusReceiverOptions options) => new Receiver();

        public override ServiceBusSender CreateSender(string queueOrTopicName) => new Sender(Sent);

        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Sender(List<string> sent) : ServiceBusSender
    {
        public override Task SendMessageAsync(ServiceBusMessage message, CancellationToken cancellationToken = default)
        {
            sent.Add(message.MessageId);
            return Task.CompletedTask;
        }

        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Receiver : ServiceBusReceiver
    {
        private bool _empty;

        public override Task<IReadOnlyList<ServiceBusReceivedMessage>> ReceiveMessagesAsync(
            int maxMessages, TimeSpan? maxWaitTime = null, CancellationToken cancellationToken = default)
        {
            IReadOnlyList<ServiceBusReceivedMessage> batch = _empty
                ? []
                : [.. Enumerable.Range(1, 3).Select(i => ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: $"m{i}", sequenceNumber: i))];
            _empty = true;
            return Task.FromResult(batch);
        }

        public override Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default) => LockLost();

        public override Task AbandonMessageAsync(
            ServiceBusReceivedMessage message, IDictionary<string, object>? propertiesToModify = null, CancellationToken cancellationToken = default) =>
            LockLost();

        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static Task LockLost() =>
            Task.FromException(new ServiceBusException("The lock supplied is invalid.", ServiceBusFailureReason.MessageLockLost));
    }
}
