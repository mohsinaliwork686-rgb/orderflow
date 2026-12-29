namespace Orderflow.Stock.Data;

public enum ReservationStatus
{
    Reserved,
    Rejected,
    Released,

    /// <summary>The order was cancelled before its stock was handled. If order.placed still arrives, nothing is taken.</summary>
    CancelledFirst,
}

/// <summary>What this service knows about the stock for one order.</summary>
public sealed class Reservation
{
    private readonly List<ReservedLine> _lines = [];

    public Guid OrderId { get; private set; }

    public ReservationStatus Status { get; private set; }

    /// <summary>What was taken from the shelf. Empty if nothing was.</summary>
    public IReadOnlyList<ReservedLine> Lines => _lines;

    /// <summary>Why it was rejected.</summary>
    public string? Reason { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static Reservation Reserved(Guid orderId, IEnumerable<ReservedLine> lines, DateTimeOffset now)
    {
        var reservation = new Reservation { OrderId = orderId, Status = ReservationStatus.Reserved, UpdatedAt = now };
        reservation._lines.AddRange(lines);
        return reservation;
    }

    public static Reservation Rejected(Guid orderId, string reason, DateTimeOffset now) =>
        new() { OrderId = orderId, Status = ReservationStatus.Rejected, Reason = reason, UpdatedAt = now };

    public static Reservation CancelledFirst(Guid orderId, DateTimeOffset now) =>
        new() { OrderId = orderId, Status = ReservationStatus.CancelledFirst, UpdatedAt = now };

    public void MarkReleased(DateTimeOffset now) => (Status, UpdatedAt) = (ReservationStatus.Released, now);
}

public sealed class ReservedLine(string sku, int quantity)
{
    public string Sku { get; private set; } = sku;

    public int Quantity { get; private set; } = quantity;
}
