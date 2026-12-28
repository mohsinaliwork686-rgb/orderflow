namespace Orderflow.Messaging.Contracts;

/// <summary>
/// What one service tells the others. The type is a name of its own and not the C# class name, so renaming a class
/// can't break a message that is already on its way.
/// </summary>
public interface IMessage
{
    static abstract string Topic { get; }

    static abstract string Type { get; }

    /// <summary>Every message is about one order.</summary>
    Guid OrderId { get; }
}

/// <summary>One topic per sending service. The names match servicebus/config.json.</summary>
public static class Topics
{
    public const string Orders = "orders";
}
