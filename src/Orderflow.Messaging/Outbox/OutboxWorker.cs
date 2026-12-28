using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Orderflow.Messaging.Outbox;

/// <summary>Keeps the outbox empty for as long as the service runs.</summary>
public sealed partial class OutboxWorker<TContext>(
    OutboxDispatcher<TContext> dispatcher,
    OutboxSignal signal,
    TimeProvider clock,
    IOptions<OutboxOptions> options,
    ILogger<OutboxWorker<TContext>> log) : BackgroundService
    where TContext : DbContext, IOutboxContext
{
    private static readonly TimeSpan _cleanupInterval = TimeSpan.FromHours(1);

    /// <summary>1 second after the first failure, then 2, 4, 8 and so on, up to the longest delay.</summary>
    public static TimeSpan RetryDelay(int failures, TimeSpan longest) =>
        TimeSpan.FromSeconds(Math.Min(Math.Pow(2, Math.Min(failures, 30) - 1), longest.TotalSeconds));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failures = 0;
        var nextCleanup = clock.GetUtcNow();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var sent = await dispatcher.SendBatchAsync(stoppingToken);
                if (failures > 0)
                {
                    LogRecovered(log, failures);
                    failures = 0;
                }

                // A full batch means more is waiting, so go straight on.
                if (sent == options.Value.BatchSize)
                {
                    continue;
                }

                if (clock.GetUtcNow() >= nextCleanup)
                {
                    await dispatcher.DeleteOldAsync(stoppingToken);
                    nextCleanup = clock.GetUtcNow() + _cleanupInterval;
                }

                await signal.WaitAsync(options.Value.PollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                // Nothing is lost: the messages are still in the table. New orders don't cut this wait short, or a busy
                // shop would keep hammering a broker that is trying to come back.
                failures++;
                var delay = RetryDelay(failures, options.Value.LongestRetryDelay);
                LogFailure(log, failures, delay.TotalSeconds, error.Message);
                await Task.Delay(delay, clock, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sending from the outbox failed {Failures} time(s) in a row; trying again in {Seconds} s: {Error}")]
    private static partial void LogFailure(ILogger logger, int failures, double seconds, string error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sending from the outbox works again after {Failures} failure(s)")]
    private static partial void LogRecovered(ILogger logger, int failures);
}
