using System.Diagnostics;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Orderflow.Messaging.Outbox;
using Orderflow.Testing;

namespace Orderflow.Messaging.Tests;

public sealed class OutboxWorkerTests(PostgresFixture postgres)
{
    private readonly FakeBroker _broker = new();
    private readonly OutboxSignal _signal = new();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private OutboxWorker<OutboxOnlyContext> Worker(Contexts database, OutboxOptions options)
    {
        var settings = Options.Create(options);
        var dispatcher = new OutboxDispatcher<OutboxOnlyContext>(database, _broker, TimeProvider.System, settings);
        return new(dispatcher, _signal, TimeProvider.System, settings, NullLogger<OutboxWorker<OutboxOnlyContext>>.Instance);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        var waited = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(15), "Waited 15 seconds for something that didn't happen.");
            await Task.Delay(10, Cancel);
        }
    }

    [Fact]
    public async Task A_wake_up_sends_at_once_and_does_not_wait_for_the_next_look()
    {
        var database = await postgres.NewDatabaseAsync();
        using var worker = Worker(database, new OutboxOptions { PollInterval = TimeSpan.FromMinutes(10) });
        await worker.StartAsync(Cancel);

        // The first message shows that the worker has had its look, so only a wake-up can make it look again.
        var first = await database.SaveMessagesAsync(1);
        _signal.Wake();
        await UntilAsync(() => _broker.Received.Count == 1);

        var second = await database.SaveMessagesAsync(1);
        _signal.Wake();

        await UntilAsync(() => _broker.Received.Count == 2);
        Assert.Equal([.. first, .. second], _broker.Received);
        await worker.StopAsync(Cancel);
    }

    [Fact]
    public async Task Without_a_wake_up_the_next_look_finds_the_message()
    {
        var database = await postgres.NewDatabaseAsync();
        using var worker = Worker(database, new OutboxOptions { PollInterval = TimeSpan.FromMilliseconds(50) });
        await worker.StartAsync(Cancel);

        await database.SaveMessagesAsync(1);

        await UntilAsync(() => _broker.Received.Count == 1);
        await worker.StopAsync(Cancel);
    }

    [Fact]
    public async Task More_than_one_batch_goes_out_without_waiting_in_between()
    {
        var database = await postgres.NewDatabaseAsync();
        var saved = await database.SaveMessagesAsync(25);
        using var worker = Worker(database, new OutboxOptions { BatchSize = 10, PollInterval = TimeSpan.FromMinutes(10) });

        await worker.StartAsync(Cancel);

        await UntilAsync(() => _broker.Received.Count == 25);
        Assert.Equal(saved, _broker.Received);
        await worker.StopAsync(Cancel);
    }

    [Fact]
    public async Task The_worker_lives_through_an_outage_and_sends_what_waited()
    {
        var database = await postgres.NewDatabaseAsync();
        var saved = await database.SaveMessagesAsync(3);
        _broker.Down = true;
        using var worker = Worker(database, new OutboxOptions { LongestRetryDelay = TimeSpan.FromMilliseconds(20) });
        await worker.StartAsync(Cancel);
        await UntilAsync(() => _broker.Calls >= 3);

        _broker.Down = false;

        await UntilAsync(() => _broker.Received.Count == 3);
        Assert.Equal(saved, _broker.Received);
        await worker.StopAsync(Cancel);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(5, 16)]
    [InlineData(6, 30)]
    [InlineData(5000, 30)]
    public void The_wait_doubles_up_to_the_longest_one(int failures, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), OutboxWorker<OutboxOnlyContext>.RetryDelay(failures, TimeSpan.FromSeconds(30)));

    [Fact]
    public async Task Many_wake_ups_count_as_one()
    {
        for (var i = 0; i < 5; i++)
        {
            _signal.Wake();
        }

        var waited = Stopwatch.StartNew();
        await _signal.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
        Assert.True(waited.Elapsed < TimeSpan.FromSeconds(10), "The wake-up didn't end the wait.");

        waited.Restart();
        await _signal.WaitAsync(TimeSpan.FromMilliseconds(100), Cancel);
        Assert.True(waited.Elapsed >= TimeSpan.FromMilliseconds(80));
    }
}
