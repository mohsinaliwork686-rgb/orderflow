namespace Orderflow.Orders.Data;

public enum OrderStatus
{
    /// <summary>Accepted, and waiting to hear from Payments and Stock.</summary>
    Pending,
    /// <summary>The money is taken and the stock put aside.</summary>
    Confirmed,

    /// <summary>One of the two said no.</summary>
    Cancelled,
}

/// <summary>What Payments or Stock said about an order.</summary>
public enum Answer
{
    Waiting,
    Yes,
    No,
}

public sealed class Order
{
    private readonly List<OrderLine> _lines = [];

    public Guid Id { get; private set; }

    public OrderStatus Status { get; private set; }

    public Answer Payment { get; private set; }

    public Answer Stock { get; private set; }

    /// <summary>What the first side to say no gave as its reason.</summary>
    public string? CancelReason { get; private set; }

    public long TotalCents { get; private set; }

    public DateTimeOffset PlacedAt { get; private set; }

    /// <summary>When it was confirmed or cancelled.</summary>
    public DateTimeOffset? SettledAt { get; private set; }

    /// <summary>What the customer's side sent to mark this one order, however often it asks for it.</summary>
    public string IdempotencyKey { get; private set; } = "";

    /// <summary>A hash of the basket, to notice when a key comes back with a different one.</summary>
    public string BasketHash { get; private set; } = "";

    public IReadOnlyList<OrderLine> Lines => _lines;

    public static Order Place(string idempotencyKey, string basketHash, IEnumerable<(Product Product, int Quantity)> basket, DateTimeOffset now)
    {
        var order = new Order
        {
            Id = Guid.CreateVersion7(now),
            Status = OrderStatus.Pending,
            PlacedAt = now,
            IdempotencyKey = idempotencyKey,
            BasketHash = basketHash,
        };
        order._lines.AddRange(basket.Select((item, index) => new OrderLine(index + 1, item.Product.Sku, item.Quantity, item.Product.PriceCents)));
        order.TotalCents = order._lines.Sum(line => line.Quantity * line.UnitPriceCents);
        return order;
    }

    public void PaymentTaken(DateTimeOffset now)
    {
        Payment = Answer.Yes;
        ConfirmIfBothSaidYes(now);
    }

    public void StockReserved(DateTimeOffset now)
    {
        Stock = Answer.Yes;
        ConfirmIfBothSaidYes(now);
    }

    /// <summary>True if this is what cancelled the order, and so the other side has to hear about it.</summary>
    public bool PaymentDeclined(string reason, DateTimeOffset now)
    {
        Payment = Answer.No;
        return Cancel($"payment declined: {reason}", now);
    }

    /// <inheritdoc cref="PaymentDeclined"/>
    public bool StockRejected(string reason, DateTimeOffset now)
    {
        Stock = Answer.No;
        return Cancel(reason, now);
    }

    private void ConfirmIfBothSaidYes(DateTimeOffset now)
    {
        if (Payment == Answer.Yes && Stock == Answer.Yes)
        {
            (Status, SettledAt) = (OrderStatus.Confirmed, now);
        }
    }

    private bool Cancel(string reason, DateTimeOffset now)
    {
        if (Status == OrderStatus.Cancelled)
        {
            // The other side said no first, and has nothing to undo.
            return false;
        }

        (Status, CancelReason, SettledAt) = (OrderStatus.Cancelled, reason, now);
        return true;
    }
}

/// <summary>The price is copied from the catalogue, so a later price change doesn't touch orders already placed.</summary>
public sealed class OrderLine(int number, string sku, int quantity, long unitPriceCents)
{
    public int Number { get; private set; } = number;

    public string Sku { get; private set; } = sku;

    public int Quantity { get; private set; } = quantity;

    public long UnitPriceCents { get; private set; } = unitPriceCents;
}

public sealed class Product
{
    public required string Sku { get; init; }

    public required string Name { get; set; }

    public required long PriceCents { get; set; }
}
