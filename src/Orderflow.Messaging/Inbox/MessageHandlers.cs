using System.Text.Json;

using Microsoft.Extensions.DependencyInjection;

using Orderflow.Messaging.Contracts;

namespace Orderflow.Messaging.Inbox;

/// <summary>Which handler a service has for which type of message.</summary>
public sealed class MessageHandlers
{
    private readonly Dictionary<string, (string Topic, Func<string, ReadMessage> Read)> _byType = [];

    /// <summary>The topics this service has to read, which follow from the messages it handles.</summary>
    public IEnumerable<string> Topics => _byType.Values.Select(entry => entry.Topic).Distinct();

    internal void Add<TMessage>()
        where TMessage : class, IMessage => _byType.Add(TMessage.Type, (TMessage.Topic, Read<TMessage>));

    internal ReadMessage Read(IncomingMessage incoming) => _byType.TryGetValue(incoming.Type, out var entry)
        ? entry.Read(incoming.Body)
        : throw new UnreadableMessageException($"This service has no handler for \"{incoming.Type}\".");

    private static ReadMessage Read<TMessage>(string body)
        where TMessage : class, IMessage
    {
        TMessage message;
        try
        {
            message = JsonSerializer.Deserialize<TMessage>(body, MessageJson.Options) ?? throw new JsonException("The body is null.");
        }
        catch (JsonException error)
        {
            throw new UnreadableMessageException($"The body isn't a valid \"{TMessage.Type}\": {error.Message}", error);
        }

        return new(message.OrderId, (services, cancellationToken) =>
            services.GetRequiredService<IMessageHandler<TMessage>>().HandleAsync(message, cancellationToken));
    }
}

/// <summary>A message that could be read, and what this service does with it.</summary>
internal sealed record ReadMessage(Guid OrderId, Func<IServiceProvider, CancellationToken, Task> HandleAsync);

/// <summary>A message as it came from the broker.</summary>
public sealed record IncomingMessage(Guid Id, string Type, string Body);

/// <summary>Trying this message again can't help, whatever the state of the database.</summary>
public sealed class UnreadableMessageException(string message, Exception? inner = null) : Exception(message, inner);
