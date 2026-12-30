namespace Orderflow.Messaging.Inbox;

public sealed class InboxOptions
{
    public const string Section = "Inbox";

    /// <summary>Off in tests that hand over the messages themselves.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How many messages one copy of the service handles at the same time, from each of its subscriptions.</summary>
    public int AtOnce { get; set; } = 8;

    /// <summary>Whether a message that was handled before is dropped. Off only in the crash test's control run.</summary>
    public bool DropRepeats { get; set; } = true;

    /// <summary>
    /// How long to wait after each failure before the message is tried again. After one more failure than there are
    /// waits, it goes to the dead-letter queue. Null means <see cref="DefaultRetryDelays"/>. They aren't filled in here,
    /// because the configuration adds to a list it finds and doesn't replace it.
    /// </summary>
    public IReadOnlyList<TimeSpan>? RetryDelays { get; set; }

    /// <summary>Five tries in about a minute.</summary>
    public static IReadOnlyList<TimeSpan> DefaultRetryDelays { get; } =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(40)];

    /// <summary>
    /// Ids are kept this long and then deleted. It has to be longer than a message can live on the broker, or a very late
    /// copy would be taken for a new message.
    /// </summary>
    public TimeSpan KeepFor { get; set; } = TimeSpan.FromDays(7);
}
