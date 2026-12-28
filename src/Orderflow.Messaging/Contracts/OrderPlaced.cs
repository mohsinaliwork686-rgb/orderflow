namespace Orderflow.Messaging.Contracts;

/// <summary>An order was accepted. It holds all that Payments and Stock need, so neither has to ask Orders.</summary>
public sealed record OrderPlaced(Guid OrderId, long TotalCents, IReadOnlyList<OrderedItem> Items) : IMessage
{
    public static string Topic => Topics.Orders;

    public static string Type => "order.placed";
}

public sealed record OrderedItem(string Sku, int Quantity);
