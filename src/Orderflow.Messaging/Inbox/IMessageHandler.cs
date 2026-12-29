using Orderflow.Messaging.Contracts;

namespace Orderflow.Messaging.Inbox;

/// <summary>
/// What a service does with one type of message. It changes the service's scoped database context, and doesn't save: the
/// inbox saves the changes and the message's id together. While it runs, no other message about the same order is being
/// handled in this service.
/// </summary>
public interface IMessageHandler<in TMessage>
    where TMessage : class, IMessage
{
    Task HandleAsync(TMessage message, CancellationToken cancellationToken);
}
