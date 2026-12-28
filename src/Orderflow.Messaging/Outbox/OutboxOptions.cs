namespace Orderflow.Messaging.Outbox;

public sealed class OutboxOptions
{
    public const string Section = "Outbox";

    /// <summary>Off in tests that send by hand, one pass at a time.</summary>
    public bool Enabled { get; set; } = true;

    public int BatchSize { get; set; } = 100;

    /// <summary>How often to look when nothing wakes the worker, such as for messages another copy left behind.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait between tries while the broker can't be reached.</summary>
    public TimeSpan LongestRetryDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Sent messages are kept this long, for looking back, and then deleted.</summary>
    public TimeSpan KeepSentFor { get; set; } = TimeSpan.FromDays(7);
}
