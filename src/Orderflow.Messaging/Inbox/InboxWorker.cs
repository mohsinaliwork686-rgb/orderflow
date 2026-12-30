using System.Diagnostics;

using Azure.Messaging.ServiceBus;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Orderflow.Messaging.Contracts;

namespace Orderflow.Messaging.Inbox;

/// <summary>Reads a service's subscriptions for as long as it runs. Any number of copies can run at once.</summary>
public sealed partial class InboxWorker<TContext>(
    ServiceBusClient client,
    InboxProcessor<TContext> inbox,
    IReadOnlyList<Subscription> subscriptions,
    TimeProvider clock,
    IOptions<InboxOptions> options,
    ILogger<InboxWorker<TContext>> log) : BackgroundService
    where TContext : DbContext, IInboxContext
{
    private static readonly TimeSpan _cleanupInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan _receiveErrorInterval = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var processors = subscriptions.Select(Open).ToList();
        try
        {
            // This doesn't wait for the broker. If it is down, the processors keep trying.
            await Task.WhenAll(processors.Select(processor => processor.StartProcessingAsync(stoppingToken)));

            while (true)
            {
                await CleanUpAsync(stoppingToken);
                await Task.Delay(_cleanupInterval, clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            // Waits for the messages being handled, which are told to stop.
            await Task.WhenAll(processors.Select(processor => processor.DisposeAsync().AsTask()));
        }
    }

    private ServiceBusProcessor Open(Subscription subscription)
    {
        var processor = client.CreateProcessor(subscription.Topic, subscription.Service, new ServiceBusProcessorOptions
        {
            AutoCompleteMessages = false,
            MaxConcurrentCalls = options.Value.AtOnce,
        });
        processor.ProcessMessageAsync += HandleAsync;

        var lastReceiveError = 0L;
        processor.ProcessErrorAsync += args =>
        {
            if (args.ErrorSource == ServiceBusErrorSource.Receive)
            {
                // While the broker is away, all of the concurrent calls fail every second or so. One line now and then will do.
                var now = clock.GetUtcNow().Ticks;
                var last = Interlocked.Read(ref lastReceiveError);
                if (now - last < _receiveErrorInterval.Ticks || Interlocked.CompareExchange(ref lastReceiveError, now, last) != last)
                {
                    return Task.CompletedTask;
                }
            }

            LogBrokerError(log, args.EntityPath, args.ErrorSource, args.Exception.Message.Split('\n')[0]);
            return Task.CompletedTask;
        };
        return processor;
    }

    private async Task HandleAsync(ProcessMessageEventArgs args)
    {
        var message = args.Message;
        using var activity = Tracing.StartHandling(message);
        try
        {
            if (!Guid.TryParse(message.MessageId, out var id))
            {
                throw new UnreadableMessageException($"The message id \"{message.MessageId}\" isn't one of ours.");
            }

            var result = await inbox.ProcessAsync(new IncomingMessage(id, message.Subject ?? "", message.Body.ToString()), args.CancellationToken);
            activity?.SetTag("inbox.result", result.ToString().ToLowerInvariant());
        }
        catch (OperationCanceledException) when (args.CancellationToken.IsCancellationRequested)
        {
            // This copy is stopping. Another one can have the message now, without waiting for its lock to run out.
            await args.AbandonMessageAsync(message, cancellationToken: CancellationToken.None);
            return;
        }
        catch (UnreadableMessageException error)
        {
            activity?.SetStatus(ActivityStatusCode.Error, error.Message);
            LogDeadLettered(log, message.Subject, message.MessageId, 1, error.Message);
            await args.DeadLetterMessageAsync(message, "unreadable", error.Message, CancellationToken.None);
            return;
        }
        catch (Exception error)
        {
            // The wait before the next try isn't part of this one.
            activity?.SetStatus(ActivityStatusCode.Error, error.Message);
            activity?.Stop();
            await TryAgainLaterAsync(args, error);
            return;
        }

        // If this fails, the message comes once more, and the inbox drops it.
        await args.CompleteMessageAsync(message, CancellationToken.None);
    }

    private async Task TryAgainLaterAsync(ProcessMessageEventArgs args, Exception error)
    {
        var message = args.Message;
        var delays = options.Value.RetryDelays ?? InboxOptions.DefaultRetryDelays;
        var reason = $"{error.GetType().Name}: {error.InnerException?.Message ?? error.Message}";
        if (message.DeliveryCount > delays.Count)
        {
            LogDeadLettered(log, message.Subject, message.MessageId, message.DeliveryCount, reason);
            await args.DeadLetterMessageAsync(message, "failed", Shorten(reason), CancellationToken.None);
            return;
        }

        // The broker gives a returned message straight back, so all the tries would be over in a moment. This copy holds on
        // to it for the wait instead, and the client keeps its lock alive.
        var delay = delays[message.DeliveryCount - 1];
        LogFailure(log, message.Subject, message.MessageId, message.DeliveryCount, delay.TotalSeconds, reason);
        await Task.Delay(delay, clock, args.CancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await args.AbandonMessageAsync(message, cancellationToken: CancellationToken.None);
    }

    /// <summary>The broker refuses a description of more than 4,096 characters.</summary>
    private static string Shorten(string reason) => reason.Length <= 1000 ? reason : reason[..1000];

    private async Task CleanUpAsync(CancellationToken cancellationToken)
    {
        try
        {
            await inbox.DeleteOldAsync(cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            LogCleanupFailed(log, error.Message);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Type} {Id} failed on try {Try}; trying again in {Seconds} s: {Error}")]
    private static partial void LogFailure(ILogger logger, string? type, string id, int @try, double seconds, string error);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Type} {Id} went to the dead-letter queue after {Tries} tries: {Error}")]
    private static partial void LogDeadLettered(ILogger logger, string? type, string id, int tries, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading {Entity} failed ({Source}); the client tries again by itself: {Error}")]
    private static partial void LogBrokerError(ILogger logger, string entity, ServiceBusErrorSource source, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleting old message ids failed; trying again in an hour: {Error}")]
    private static partial void LogCleanupFailed(ILogger logger, string error);
}
