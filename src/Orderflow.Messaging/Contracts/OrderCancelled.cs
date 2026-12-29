namespace Orderflow.Messaging.Contracts;

/// <summary>One side said no, so the other has to give the money or the stock back. It can arrive before order.placed.</summary>
public sealed record OrderCancelled(Guid OrderId, string Reason) : IMessage
{
    public static string Topic => Topics.Orders;

    public static string Type => "order.cancelled";
}
