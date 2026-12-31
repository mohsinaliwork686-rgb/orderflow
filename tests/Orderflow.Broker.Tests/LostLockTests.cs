using Azure.Messaging.ServiceBus;

using Orderflow.DeadLetters;
using Orderflow.Messaging.Contracts;

namespace Orderflow.Broker.Tests;

/// <summary>A lost lock can't be brought about on the emulator, so here the broker is made up.</summary>
public sealed class LostLockTests
{
    /// <summary>A message that was sent again but stayed would look as if it still had to be dealt with.</summary>
    [Theory]
    [InlineData(null, new[] { "m1", "m2", "m3" }, new long[0])]
    [InlineData(2L, new[] { "m2" }, new[] { 1L, 3L })]
    public async Task A_message_is_deleted_on_the_second_try_and_not_sent_twice(long? number, string[] sent, long[] left)
    {
        await using var client = new ForgetfulClient(locksLost: 1);

        Assert.Equal(sent.Length, await SendAgainAsync(client, number));

        Assert.Equal(sent, client.Sent);
        Assert.Equal(left, client.Queue.Select(message => message.SequenceNumber));
    }

    [Theory]
    [InlineData(null, new[] { "m1", "m2", "m3" })]
    [InlineData(2L, new[] { "m2" })]
    public async Task It_ends_when_every_lock_is_lost_and_sends_nothing_twice(long? number, string[] sent)
    {
        await using var client = new ForgetfulClient(locksLost: int.MaxValue);

        Assert.Equal(sent.Length, await SendAgainAsync(client, number));

        Assert.Equal(sent, client.Sent);
        Assert.Equal(3, client.Queue.Count);
    }

    private static Task<int> SendAgainAsync(ServiceBusClient client, long? number) =>
        new DeadLetterQueues(client).SendAgainAsync(new Subscription(Topics.Orders, "stock"), number, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

    /// <param name="locksLost">How many times each message's lock is lost before it can be deleted.</param>
    private sealed class ForgetfulClient(int locksLost) : ServiceBusClient
    {
        public List<string> Sent { get; } = [];

        public List<ServiceBusReceivedMessage> Queue { get; } =
            [.. Enumerable.Range(1, 3).Select(i => ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: $"m{i}", sequenceNumber: i))];

        public override ServiceBusReceiver CreateReceiver(string topicName, string subscriptionName, ServiceBusReceiverOptions options) =>
            new Receiver(Queue, locksLost);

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

    private sealed class Receiver(List<ServiceBusReceivedMessage> queue, int locksLost) : ServiceBusReceiver
    {
        private readonly HashSet<long> _locked = [];
        private readonly Dictionary<long, int> _lost = [];

        public override Task<IReadOnlyList<ServiceBusReceivedMessage>> ReceiveMessagesAsync(
            int maxMessages, TimeSpan? maxWaitTime = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ServiceBusReceivedMessage>>([.. queue.Where(message => _locked.Add(message.SequenceNumber))]);

        public override Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default)
        {
            _locked.Remove(message.SequenceNumber);
            var lost = _lost.GetValueOrDefault(message.SequenceNumber);
            if (lost < locksLost)
            {
                _lost[message.SequenceNumber] = lost + 1;
                return LockLost();
            }

            queue.Remove(message);
            return Task.CompletedTask;
        }

        public override Task AbandonMessageAsync(
            ServiceBusReceivedMessage message, IDictionary<string, object>? propertiesToModify = null, CancellationToken cancellationToken = default) =>
            LockLost();

        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static Task LockLost() =>
            Task.FromException(new ServiceBusException("The lock supplied is invalid.", ServiceBusFailureReason.MessageLockLost));
    }
}
