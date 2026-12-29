namespace Orderflow.Messaging.Contracts;

public sealed record StockReserved(Guid OrderId) : IMessage
{
    public static string Topic => Topics.Stock;

    public static string Type => "stock.reserved";
}

public sealed record StockRejected(Guid OrderId, string Reason) : IMessage
{
    public static string Topic => Topics.Stock;

    public static string Type => "stock.rejected";
}
