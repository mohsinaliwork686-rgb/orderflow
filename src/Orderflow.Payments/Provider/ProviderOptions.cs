namespace Orderflow.Payments.Provider;

public sealed class ProviderOptions
{
    public const string Section = "Provider";

    /// <summary>How long the provider takes to answer. Zero, unless a test wants it to be as slow as a real one.</summary>
    public TimeSpan AnswerTime { get; set; }

    /// <summary>Whether a charge is sent with the order's id as its key. Off only in the crash test's control run.</summary>
    public bool SendKey { get; set; } = true;
}
