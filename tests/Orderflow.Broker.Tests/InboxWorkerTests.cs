using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;

using Azure.Messaging.ServiceBus;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Orderflow.DeadLetters;
using Orderflow.Messaging;
using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Inbox;
using Orderflow.Messaging.Outbox;
using Orderflow.Testing;

namespace Orderflow.Broker.Tests;

/// <summary>The whole way of a message: a real broker, a real worker, a real database, and the page for the failed ones.</summary>
[Collection(EmulatorFixture.OneAtATime)]
public sealed partial class InboxWorkerTests(EmulatorFixture emulator, PostgresFixture postgres)
{
    private static readonly Subscription _payments = new(Topics.Payments, "orders");

    private readonly Guid _order = Guid.NewGuid();
    private readonly DeadLetterQueues _deadLetters = new(emulator.Client);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private Task<NotesService> NewServiceAsync(string? database = null, TimeSpan? retryDelay = null) => NotesService.NewAsync(database ?? postgres.NewDatabase(), builder =>
    {
        builder.Configuration["Inbox:Enabled"] = "true";
        builder.Services.AddSingleton(emulator.Client);
        builder.Services.PostConfigure<InboxOptions>(options =>
            options.RetryDelays = [.. Enumerable.Repeat(retryDelay ?? TimeSpan.FromMilliseconds(100), 4)]);
    });

    private Task SendAsync(params IEnumerable<OutboxMessage> messages) =>
        new ServiceBusPublisher(emulator.Client).PublishAsync([.. messages], Cancel);

    private static OutboxMessage Paid(Guid order) => OutboxMessage.From(new PaymentTaken(order, 1250), DateTimeOffset.UtcNow);

    [Fact]
    public async Task Every_message_is_handled_and_a_second_copy_is_dropped()
    {
        await using var service = await NewServiceAsync();
        await service.StartAsync();
        var messages = Enumerable.Range(0, 20).Select(_ => Paid(Guid.NewGuid())).ToList();
        var reserved = OutboxMessage.From(new StockReserved(messages[0].OrderId), DateTimeOffset.UtcNow);

        await SendAsync([.. messages, .. messages, reserved]);

        foreach (var message in messages)
        {
            await Wait.UntilAsync("a note for every order", async () => (await service.NotesAsync(message.OrderId)).Contains("paid"));
        }

        await Wait.UntilAsync("a note from the other topic", async () => (await service.NotesAsync(reserved.OrderId)).Contains("reserved"));
        await AssertNothingLeftAsync();
        foreach (var message in messages.Skip(1))
        {
            Assert.Equal(["paid"], await service.NotesAsync(message.OrderId));
        }
    }

    [Fact]
    public async Task Handling_a_message_joins_the_trace_that_sent_it_and_passes_it_on()
    {
        using var recorder = new ActivityListener
        {
            ShouldListenTo = source => source.Name == Tracing.SourceName,
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(recorder);
        await using var service = await NewServiceAsync();
        await service.StartAsync();
        using var request = new Activity("a request").SetIdFormat(ActivityIdFormat.W3C).Start();
        var message = Paid(_order);
        request.Stop();

        await SendAsync(message);

        await Wait.UntilAsync("handled", async () => (await service.NotesAsync(_order)).Count == 1);
        await using var db = service.Db();
        var next = await db.Outbox.SingleAsync(m => m.OrderId == _order, Cancel);
        Assert.StartsWith($"00-{request.TraceId}-", next.TraceParent);
        Assert.NotEqual(message.TraceParent, next.TraceParent);
    }

    [Fact]
    public async Task A_message_that_fails_a_few_times_gets_through_by_itself()
    {
        await using var service = await NewServiceAsync();
        var tries = 0;
        service.Trouble.Halfway = (_, _) => ++tries < 5 ? throw new InvalidOperationException("Not yet.") : Task.CompletedTask;
        await service.StartAsync();
        var waited = Stopwatch.StartNew();

        await SendAsync(Paid(_order));

        await Wait.UntilAsync("handled", async () => (await service.NotesAsync(_order)).Count == 1);
        Assert.Equal(5, tries);
        Assert.True(waited.Elapsed >= TimeSpan.FromMilliseconds(400), "It didn't wait 100 ms after each of the four failures.");
        Assert.Empty(await _deadLetters.ListAsync(Cancel));
    }

    [Fact]
    public async Task A_message_that_always_fails_waits_on_the_page_and_goes_through_when_it_is_sent_again()
    {
        await using var service = await NewServiceAsync();
        var tries = 0;
        service.Trouble.Halfway = (_, _) =>
        {
            tries++;
            throw new InvalidOperationException("The <price> is missing.");
        };
        await service.StartAsync();
        await using var page = new DeadLettersPage(emulator.Client);
        using var browser = page.CreateClient();
        Assert.Contains("None. Every message was handled.", await browser.GetStringAsync("/", Cancel));
        var message = Paid(_order);

        await SendAsync(message);
        await Wait.UntilAsync("given up", async () => (await _deadLetters.ListAsync(Cancel)).Count == 1);

        Assert.Equal(5, tries);
        var failed = Assert.Single(await _deadLetters.ListAsync(Cancel));
        Assert.Equal(
            (_payments, "payment.taken", _order.ToString(), "failed", "InvalidOperationException: The <price> is missing.", message.Body),
            (failed.Subscription, failed.Type, failed.OrderId, failed.Reason, failed.Error, failed.Body));
        var html = await browser.GetStringAsync("/", Cancel);
        Assert.Contains(_order.ToString(), html);
        Assert.Contains("The &lt;price&gt; is missing.", html);

        // Not for a queue that doesn't exist, and not for a request that another website made the browser send.
        using var wrongQueue = await PostAsync(browser, html, "payments", "someone", null);
        Assert.Equal(HttpStatusCode.NotFound, wrongQueue.StatusCode);
        using var otherSite = await PostAsync(browser, "", "payments", "orders", failed.Number);
        Assert.Equal(HttpStatusCode.BadRequest, otherSite.StatusCode);

        service.Trouble.Halfway = (_, _) => Task.CompletedTask;
        html = await PressAsync(browser, html, "payments", "orders", failed.Number);

        Assert.Contains("1 message was sent again.", html);
        await Wait.UntilAsync("handled", async () => (await service.NotesAsync(_order)).Count == 1);

        // With another id, a service that had handled it already would do it all again.
        await using var db = service.Db();
        Assert.Equal(message.Id, (await db.Inbox.SingleAsync(Cancel)).Id);
        Assert.Contains("None. Every message was handled.", await browser.GetStringAsync("/", Cancel));
        await AssertNothingLeftAsync();
    }

    [Fact]
    public async Task Only_the_chosen_message_is_sent_again_and_then_all_the_others()
    {
        await using var service = await NewServiceAsync();
        service.Trouble.Halfway = (_, _) => throw new InvalidOperationException("Always.");
        await service.StartAsync();
        await SendAsync(Enumerable.Range(0, 4).Select(_ => Paid(Guid.NewGuid())));
        await Wait.UntilAsync("given up on four", async () => (await _deadLetters.ListAsync(Cancel)).Count == 4);
        service.Trouble.Halfway = (_, _) => Task.CompletedTask;
        var failed = await _deadLetters.ListAsync(Cancel);

        Assert.Equal(1, await _deadLetters.SendAgainAsync(_payments, failed[2].Number, Cancel));

        await Wait.UntilAsync("the chosen one handled", async () => (await service.NotesAsync(Guid.Parse(failed[2].OrderId))).Count == 1);
        Assert.Equal(3, (await _deadLetters.ListAsync(Cancel)).Count);
        Assert.Equal(0, await _deadLetters.SendAgainAsync(_payments, failed[2].Number, Cancel));

        Assert.Equal(3, await _deadLetters.SendAgainAsync(_payments, null, Cancel));
        foreach (var message in failed)
        {
            await Wait.UntilAsync("all handled", async () => (await service.NotesAsync(Guid.Parse(message.OrderId))).Count == 1);
        }

        Assert.Empty(await _deadLetters.ListAsync(Cancel));
    }

    /// <summary>It comes back a moment after it was sent, and "Send all again" must not chase it for ever.</summary>
    [Fact]
    public async Task A_message_nobody_can_read_is_put_aside_at_once_and_sending_it_again_ends()
    {
        await using var service = await NewServiceAsync(retryDelay: TimeSpan.FromMinutes(5));
        await service.StartAsync();
        await using var sender = emulator.Client.CreateSender(Topics.Payments);
        await sender.SendMessageAsync(new ServiceBusMessage("not json") { MessageId = Guid.NewGuid().ToString(), Subject = "payment.taken" }, Cancel);
        await sender.SendMessageAsync(new ServiceBusMessage("{}") { MessageId = "somebody else's", Subject = "payment.taken" }, Cancel);
        await Wait.UntilAsync("both put aside", async () => (await _deadLetters.ListAsync(Cancel)).Count == 2);

        var failed = await _deadLetters.ListAsync(Cancel);
        Assert.All(failed, message => Assert.Equal("unreadable", message.Reason));
        Assert.Contains(failed, message => message.Body == "not json" && message.Error.Contains("isn't a valid"));
        Assert.Contains(failed, message => message.Error.Contains("somebody else's"));

        Assert.Equal(2, await _deadLetters.SendAgainAsync(_payments, null, Cancel).WaitAsync(TimeSpan.FromSeconds(30), Cancel));
        await Wait.UntilAsync("both back", async () => (await _deadLetters.ListAsync(Cancel)).Count == 2);
        await EmptyAsync(SubQueue.DeadLetter);
    }

    [Fact]
    public async Task A_copy_that_stops_hands_its_message_over_at_once()
    {
        var database = postgres.NewDatabase();
        await using var stopping = await NewServiceAsync(database);
        await using var next = await NewServiceAsync(database);
        var arrived = new TaskCompletionSource();
        stopping.Trouble.Halfway = (_, cancellationToken) =>
        {
            arrived.TrySetResult();
            return Task.Delay(Timeout.Infinite, cancellationToken);
        };
        await stopping.StartAsync();
        await SendAsync(Paid(_order));
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(15), Cancel);

        await stopping.StopAsync();
        var waited = Stopwatch.StartNew();
        await next.StartAsync();

        // Left alone, the broker would keep the message locked for 30 seconds.
        await Wait.UntilAsync("handled by the next copy", async () => (await next.NotesAsync(_order)).Count == 1);
        Assert.True(waited.Elapsed < TimeSpan.FromSeconds(10), $"It took {waited.Elapsed.TotalSeconds:F0} seconds.");
    }

    [Fact]
    public async Task The_page_says_so_when_the_broker_cannot_be_reached()
    {
        await using var client = new ServiceBusClient(
            "Endpoint=sb://localhost:1;SharedAccessKeyName=a;SharedAccessKey=b;UseDevelopmentEmulator=true;",
            new ServiceBusClientOptions { RetryOptions = { MaxRetries = 0, TryTimeout = TimeSpan.FromSeconds(2) } });
        await using var page = new DeadLettersPage(client);
        using var browser = page.CreateClient();

        using var response = await browser.GetAsync("/", Cancel);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync(Cancel);
        Assert.Contains("The broker can't be reached", WebUtility.HtmlDecode(html));
        Assert.DoesNotContain("Every message was handled", html);
    }

    /// <summary>Everything was completed on the broker, and nothing was given up on.</summary>
    private async Task AssertNothingLeftAsync()
    {
        await Wait.UntilAsync("both subscriptions empty", async () =>
        {
            foreach (var topic in (string[])[Topics.Payments, Topics.Stock])
            {
                await using var receiver = emulator.Client.CreateReceiver(topic, "orders");
                if (await receiver.PeekMessageAsync(cancellationToken: Cancel) is not null)
                {
                    return false;
                }
            }

            return true;
        });
        Assert.Empty(await _deadLetters.ListAsync(Cancel));
    }

    private async Task EmptyAsync(SubQueue queue)
    {
        await using var receiver = emulator.Client.CreateReceiver(Topics.Payments, "orders", new ServiceBusReceiverOptions
        {
            SubQueue = queue,
            ReceiveMode = ServiceBusReceiveMode.ReceiveAndDelete,
        });
        while (await receiver.ReceiveMessagesAsync(100, TimeSpan.FromSeconds(2), Cancel) is { Count: > 0 })
        {
        }
    }

    private static async Task<string> PressAsync(HttpClient browser, string html, string topic, string service, long? number)
    {
        using var response = await PostAsync(browser, html, topic, service, number);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(Cancel);
    }

    /// <summary>What a button on the page does. The token shows that the request came from the page.</summary>
    private static async Task<HttpResponseMessage> PostAsync(HttpClient browser, string html, string topic, string service, long? number)
    {
        Dictionary<string, string> form = new()
        {
            ["topic"] = topic,
            ["service"] = service,
            ["__RequestVerificationToken"] = Token().Match(html).Groups[1].Value,
        };
        if (number is not null)
        {
            form["number"] = number.Value.ToString();
        }

        return await browser.PostAsync("/", new FormUrlEncodedContent(form), Cancel);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    private sealed class DeadLettersPage(ServiceBusClient client) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) =>
            builder.UseEnvironment("Testing").ConfigureTestServices(services => services.AddSingleton(client));
    }
}
