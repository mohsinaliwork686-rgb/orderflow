namespace Orderflow.Messaging.Outbox;

public interface IMessagePublisher
{
    /// <summary>
    /// Returns once the broker has every message. If it throws, some may have been sent, and all of them will be sent again.
    /// </summary>
    Task PublishAsync(IReadOnlyList<OutboxMessage> messages, CancellationToken cancellationToken);
}
