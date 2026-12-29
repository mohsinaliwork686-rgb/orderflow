namespace Orderflow.Messaging.Contracts;

public sealed record PaymentTaken(Guid OrderId, long AmountCents) : IMessage
{
    public static string Topic => Topics.Payments;

    public static string Type => "payment.taken";
}

public sealed record PaymentDeclined(Guid OrderId, string Reason) : IMessage
{
    public static string Topic => Topics.Payments;

    public static string Type => "payment.declined";
}
