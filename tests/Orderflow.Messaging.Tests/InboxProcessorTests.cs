using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Inbox;
using Orderflow.Testing;

namespace Orderflow.Messaging.Tests;

public sealed class InboxProcessorTests(PostgresFixture postgres)
{
    private readonly Guid _order = Guid.NewGuid();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private Task<NotesService> NewServiceAsync(Action<HostApplicationBuilder>? change = null) =>
        NotesService.NewAsync(postgres.NewDatabase(), change);

    private static IncomingMessage Paid(Guid order, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), PaymentTaken.Type, JsonSerializer.Serialize(new PaymentTaken(order, 1250), MessageJson.Options));

    private static IncomingMessage Reserved(Guid order) =>
        new(Guid.NewGuid(), StockReserved.Type, JsonSerializer.Serialize(new StockReserved(order), MessageJson.Options));

    private static async Task<(int Notes, int Inbox, int Outbox)> CountAsync(NotesService service)
    {
        await using var db = service.Db();
        return (await db.Notes.CountAsync(Cancel), await db.Inbox.CountAsync(Cancel), await db.Outbox.CountAsync(Cancel));
    }

    [Fact]
    public async Task A_message_handled_before_is_not_handled_again()
    {
        await using var service = await NewServiceAsync();
        var message = Paid(_order);

        Assert.Equal(InboxResult.Handled, await service.Inbox.ProcessAsync(message, Cancel));
        Assert.Equal(InboxResult.Repeated, await service.Inbox.ProcessAsync(message, Cancel));

        Assert.Equal((1, 1, 1), await CountAsync(service));
    }

    [Fact]
    public async Task Two_messages_that_say_the_same_are_still_two()
    {
        await using var service = await NewServiceAsync();

        await service.Inbox.ProcessAsync(Paid(_order), Cancel);
        await service.Inbox.ProcessAsync(Paid(_order), Cancel);

        Assert.Equal((2, 2, 2), await CountAsync(service));
    }

    [Fact]
    public async Task A_copy_that_arrives_while_the_first_is_handled_waits_and_does_nothing()
    {
        await using var service = await NewServiceAsync();
        var (arrived, release) = StopHalfway(service);
        var message = Paid(_order);

        var first = service.Inbox.ProcessAsync(message, Cancel);
        await arrived.WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        var second = service.Inbox.ProcessAsync(message, Cancel);
        await Task.Delay(300, Cancel);
        Assert.False(second.IsCompleted);
        release.SetResult();

        Assert.Equal((InboxResult.Handled, InboxResult.Repeated), (await first, await second));
        Assert.Equal((1, 1, 1), await CountAsync(service));
    }

    /// <summary>The id must not stay behind when the work is undone, or the next try would be taken for a copy.</summary>
    [Fact]
    public async Task When_handling_fails_nothing_is_saved_and_the_next_try_does_all_of_it()
    {
        await using var service = await NewServiceAsync();
        var message = Paid(_order);
        service.Trouble.Halfway = (_, _) => throw new InvalidOperationException("Halfway.");

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.Inbox.ProcessAsync(message, Cancel));
        Assert.Equal((0, 0, 0), await CountAsync(service));

        service.Trouble.Halfway = (_, _) => Task.CompletedTask;
        Assert.Equal(InboxResult.Handled, await service.Inbox.ProcessAsync(message, Cancel));
        Assert.Equal((1, 1, 1), await CountAsync(service));
    }

    [Fact]
    public async Task When_the_process_dies_halfway_the_next_copy_can_start_at_once()
    {
        await using var service = await NewServiceAsync();
        var message = Paid(_order);

        // The database connection is cut in the middle: what a killed process looks like from there.
        service.Trouble.Halfway = async (_, _) =>
        {
            await using var db = service.Db();
            await db.Database.ExecuteSqlAsync(
                $"""
                SELECT pg_terminate_backend(pid) FROM pg_stat_activity
                WHERE datname = current_database() AND state = 'idle in transaction' AND pid <> pg_backend_pid()
                """,
                Cancel);
        };
        await Assert.ThrowsAnyAsync<Exception>(() => service.Inbox.ProcessAsync(message, Cancel));

        service.Trouble.Halfway = (_, _) => Task.CompletedTask;
        Assert.Equal(InboxResult.Handled, await service.Inbox.ProcessAsync(message, Cancel).WaitAsync(TimeSpan.FromSeconds(10), Cancel));
        Assert.Equal((1, 1, 1), await CountAsync(service));
    }

    [Fact]
    public async Task Messages_about_one_order_are_handled_one_at_a_time_and_other_orders_do_not_wait()
    {
        await using var service = await NewServiceAsync();
        var release = new TaskCompletionSource();
        var arrived = 0;
        service.Trouble.Halfway = (order, _) =>
        {
            if (order != _order)
            {
                return Task.CompletedTask;
            }

            Interlocked.Increment(ref arrived);
            return release.Task;
        };

        var first = service.Inbox.ProcessAsync(Paid(_order), Cancel);
        await Wait.UntilAsync("the first is halfway", () => Task.FromResult(arrived == 1));
        var sameOrder = service.Inbox.ProcessAsync(Reserved(_order), Cancel);
        await service.Inbox.ProcessAsync(Reserved(Guid.NewGuid()), Cancel).WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        await Task.Delay(300, Cancel);
        Assert.Equal(1, arrived);

        release.SetResult();
        await Task.WhenAll(first, sameOrder);
        Assert.Equal(["paid", "reserved"], await service.NotesAsync(_order));
    }

    [Theory]
    [InlineData("order.exploded", "{}", "no handler for \"order.exploded\"")]
    [InlineData("", "{}", "no handler for \"\"")]
    [InlineData("payment.taken", "not json", "isn't a valid \"payment.taken\"")]
    [InlineData("payment.taken", "null", "isn't a valid \"payment.taken\"")]
    [InlineData("payment.taken", """{"orderId":"11111111-1111-1111-1111-111111111111"}""", "isn't a valid \"payment.taken\"")]
    [InlineData("payment.taken", """{"amountCents":1250}""", "isn't a valid \"payment.taken\"")]
    public async Task A_message_that_makes_no_sense_is_unreadable_and_leaves_nothing_behind(string type, string body, string says)
    {
        await using var service = await NewServiceAsync();

        var error = await Assert.ThrowsAsync<UnreadableMessageException>(() =>
            service.Inbox.ProcessAsync(new IncomingMessage(Guid.NewGuid(), type, body), Cancel));

        Assert.Contains(says, error.Message);
        Assert.Equal((0, 0, 0), await CountAsync(service));
    }

    /// <summary>A newer version of another service may send more than this one knows of.</summary>
    [Fact]
    public async Task An_extra_field_in_a_message_is_ignored()
    {
        await using var service = await NewServiceAsync();

        await service.Inbox.ProcessAsync(
            new IncomingMessage(Guid.NewGuid(), PaymentTaken.Type, $$"""{"orderId":"{{_order}}","amountCents":1250,"card":"visa"}"""), Cancel);

        Assert.Equal(["paid"], await service.NotesAsync(_order));
    }

    [Fact]
    public async Task Only_ids_from_long_ago_are_forgotten()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var service = await NewServiceAsync(builder => builder.Services.AddSingleton<TimeProvider>(clock));
        await service.Inbox.ProcessAsync(Paid(_order), Cancel);
        clock.Advance(TimeSpan.FromDays(5));
        var recent = Paid(_order);
        await service.Inbox.ProcessAsync(recent, Cancel);

        clock.Advance(TimeSpan.FromDays(3));
        Assert.Equal(1, await service.Inbox.DeleteOldAsync(Cancel));

        Assert.Equal(InboxResult.Repeated, await service.Inbox.ProcessAsync(recent, Cancel));
    }

    [Fact]
    public void Retry_delays_in_the_configuration_replace_the_ones_in_the_code()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Inbox:RetryDelays:0"] = "00:00:02" })
            .Build();

        var options = new InboxOptions();
        configuration.GetSection(InboxOptions.Section).Bind(options);

        Assert.Equal([TimeSpan.FromSeconds(2)], options.RetryDelays);
    }

    /// <summary>The first task ends when a message is halfway. It then goes no further until the second is set.</summary>
    private static (Task Arrived, TaskCompletionSource Release) StopHalfway(NotesService service)
    {
        var arrived = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        service.Trouble.Halfway = (_, _) =>
        {
            arrived.TrySetResult();
            return release.Task;
        };
        return (arrived.Task, release);
    }
}
