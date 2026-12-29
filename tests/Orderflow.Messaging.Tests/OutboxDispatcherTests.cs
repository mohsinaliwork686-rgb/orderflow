using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Orderflow.Messaging.Outbox;
using Orderflow.Testing;

namespace Orderflow.Messaging.Tests;

public sealed class OutboxDispatcherTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset _now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeBroker _broker = new();
    private readonly FakeTimeProvider _clock = new(_now);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private OutboxDispatcher<OutboxOnlyContext> Dispatcher(Contexts database, int batchSize = 100, FakeBroker? broker = null) =>
        new(database, broker ?? _broker, _clock, Options.Create(new OutboxOptions { BatchSize = batchSize }));

    [Fact]
    public async Task Messages_go_out_once_in_the_sequence_they_were_saved()
    {
        var database = await postgres.NewDatabaseAsync();
        var saved = await database.SaveMessagesAsync(5);
        var dispatcher = Dispatcher(database);

        Assert.Equal(5, await dispatcher.SendBatchAsync(Cancel));
        Assert.Equal(0, await dispatcher.SendBatchAsync(Cancel));

        Assert.Equal(saved, _broker.Received);
        Assert.Equal(1, _broker.Calls);
        await using var db = database.CreateDbContext();
        Assert.All(await db.Outbox.ToListAsync(Cancel), message => Assert.Equal(_now, message.SentAt));
    }

    [Fact]
    public async Task A_batch_takes_the_oldest_and_leaves_the_rest()
    {
        var database = await postgres.NewDatabaseAsync();
        var saved = await database.SaveMessagesAsync(5);
        var dispatcher = Dispatcher(database, batchSize: 2);

        Assert.Equal(2, await dispatcher.SendBatchAsync(Cancel));
        Assert.Equal(saved[..2], _broker.Received);

        Assert.Equal(2, await dispatcher.SendBatchAsync(Cancel));
        Assert.Equal(1, await dispatcher.SendBatchAsync(Cancel));
        Assert.Equal(saved, _broker.Received);
    }

    [Fact]
    public async Task When_the_broker_is_down_the_messages_stay_and_go_out_later()
    {
        var database = await postgres.NewDatabaseAsync();
        var saved = await database.SaveMessagesAsync(3);
        var dispatcher = Dispatcher(database);

        _broker.Down = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.SendBatchAsync(Cancel));
        Assert.Equal(3, await database.CountAsync(sent: false));

        _broker.Down = false;
        Assert.Equal(3, await dispatcher.SendBatchAsync(Cancel));
        Assert.Equal(saved, _broker.Received);
    }

    [Fact]
    public async Task A_message_not_committed_yet_is_not_sent()
    {
        var database = await postgres.NewDatabaseAsync();
        await using var db = database.CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync(Cancel);
        db.Outbox.Add(OutboxMessage.From(new Contracts.OrderPlaced(Guid.NewGuid(), 1, []), _now));
        await db.SaveChangesAsync(Cancel);

        Assert.Equal(0, await Dispatcher(database).SendBatchAsync(Cancel));

        await transaction.RollbackAsync(Cancel);
        Assert.Equal(0, await Dispatcher(database).SendBatchAsync(Cancel));
        Assert.Empty(_broker.Received);
    }

    [Fact]
    public async Task Two_copies_never_send_the_same_message_and_do_not_wait_for_each_other()
    {
        var database = await postgres.NewDatabaseAsync();
        var saved = await database.SaveMessagesAsync(4);
        var arrived = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var slowBroker = new FakeBroker
        {
            BeforeAnswering = () =>
            {
                arrived.SetResult();
                return release.Task;
            },
        };

        // The first copy is stuck in the middle of its send, holding two rows.
        var slow = Dispatcher(database, batchSize: 2, slowBroker).SendBatchAsync(Cancel);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancel);

        // The second passes over them, takes the other two and finishes while the first still holds on.
        var other = Dispatcher(database);
        Assert.Equal(2, await other.SendBatchAsync(Cancel).WaitAsync(TimeSpan.FromSeconds(10), Cancel));
        Assert.Equal(0, await other.SendBatchAsync(Cancel));
        Assert.False(slow.IsCompleted);

        release.SetResult();
        Assert.Equal(2, await slow);
        Assert.Equal(saved[..2], slowBroker.Received);
        Assert.Equal(saved[2..], _broker.Received);
        Assert.Equal(4, await database.CountAsync(sent: true));
    }

    [Fact]
    public async Task Many_copies_at_once_send_each_message_once()
    {
        var database = await postgres.NewDatabaseAsync();
        var saved = await database.SaveMessagesAsync(200);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(
            async () =>
            {
                var dispatcher = Dispatcher(database, batchSize: 7);
                while (await dispatcher.SendBatchAsync(Cancel) > 0)
                {
                }
            },
            Cancel)));

        Assert.Equal(saved.Order(), _broker.Received.Order());
        Assert.Equal(200, await database.CountAsync(sent: true));
    }

    [Fact]
    public async Task A_copy_that_dies_after_sending_leaves_the_same_messages_to_the_next_one_at_once()
    {
        var database = await postgres.NewDatabaseAsync();
        var saved = await database.SaveMessagesAsync(3);

        // The broker has the messages, and then the database connection is cut: what a killed process looks like from there.
        _broker.BeforeAnswering = async () =>
        {
            await using var db = database.CreateDbContext();
            await db.Database.ExecuteSqlAsync(
                $"""
                SELECT pg_terminate_backend(pid) FROM pg_stat_activity
                WHERE datname = current_database() AND state = 'idle in transaction' AND pid <> pg_backend_pid()
                """,
                Cancel);
        };
        await Assert.ThrowsAnyAsync<Exception>(() => Dispatcher(database).SendBatchAsync(Cancel));
        Assert.Equal(3, await database.CountAsync(sent: false));

        _broker.BeforeAnswering = null;
        Assert.Equal(3, await Dispatcher(database).SendBatchAsync(Cancel));

        // So each went out twice, with the same id both times. That is what readers use to drop the second.
        Assert.Equal([.. saved, .. saved], _broker.Received);
    }

    [Fact]
    public async Task Only_messages_sent_long_ago_are_deleted()
    {
        var database = await postgres.NewDatabaseAsync();
        var dispatcher = Dispatcher(database);
        await database.SaveMessagesAsync(2);
        await dispatcher.SendBatchAsync(Cancel);

        _clock.Advance(TimeSpan.FromDays(5));
        await database.SaveMessagesAsync(1);
        await dispatcher.SendBatchAsync(Cancel);

        // Never sent, and older than all of them. It must stay whatever its age.
        await database.SaveMessagesAsync(1, _now.AddDays(-30));

        _clock.Advance(TimeSpan.FromDays(3));
        Assert.Equal(2, await dispatcher.DeleteOldAsync(Cancel));
        Assert.Equal(1, await database.CountAsync(sent: true));
        Assert.Equal(1, await database.CountAsync(sent: false));
    }
}
