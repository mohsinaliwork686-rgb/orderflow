namespace Orderflow.Chaos.Tests;

/// <summary>The crash test is only worth something if each kind of damage would show. So here is each kind, done by hand.</summary>
public sealed class AuditTests
{
    private const long Price = 2500;

    private static readonly DateTime _now = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

    private readonly Guid _confirmed = Guid.NewGuid();
    private readonly Guid _cancelled = Guid.NewGuid();
    private readonly List<Accepted> _accepted;
    private readonly List<OrderRow> _orders;
    private readonly List<LedgerRow> _ledger;
    private readonly List<ReservationRow> _reservations;
    private readonly List<ReservedRow> _reserved;
    private readonly Dictionary<string, int> _shelfBefore = new() { ["MUG-BLUE"] = 10 };
    private readonly Dictionary<string, int> _shelf = new() { ["MUG-BLUE"] = 8 };

    /// <summary>All is well: two mugs were paid for and put aside, and another order was paid, cancelled and refunded.</summary>
    public AuditTests()
    {
        _accepted = [new("a", _confirmed), new("a", _confirmed), new("b", _cancelled)];
        _orders = [new(_confirmed, "a", "Confirmed", Price, _now, _now), new(_cancelled, "b", "Cancelled", Price, _now, _now)];
        _ledger = [new(_confirmed, "Charge", Price), new(_cancelled, "Charge", Price), new(_cancelled, "Refund", Price)];
        _reservations = [new(_confirmed, "Reserved"), new(_cancelled, "Rejected")];
        _reserved = [new(_confirmed, "MUG-BLUE", 2)];
    }

    private Findings Check() => Audit.Check(_accepted, _shelfBefore, new Books(_orders, _ledger, _reservations, _reserved, _shelf));

    private static void AssertOne(IReadOnlyList<string> found, Findings all)
    {
        Assert.Single(found);
        Assert.Single(all.All);
    }

    [Fact]
    public void Nothing_is_found_when_all_is_well() => Assert.Empty(Check().All);

    [Fact]
    public void An_accepted_order_that_is_not_in_the_database_is_lost()
    {
        _accepted.Add(new("c", Guid.NewGuid()));

        AssertOne(Check().Lost, Check());
    }

    [Fact]
    public void An_order_that_never_got_its_answers_is_lost()
    {
        _orders[0] = _orders[0] with { Status = "Pending", SettledAt = null };

        AssertOne(Check().Lost, Check());
    }

    [Fact]
    public void A_second_charge_is_doubled_and_not_reported_twice()
    {
        _ledger.Add(new(_confirmed, "Charge", Price));

        AssertOne(Check().Doubled, Check());
    }

    [Fact]
    public void A_second_charge_is_doubled_even_if_all_the_money_went_back()
    {
        _ledger.AddRange([new(_cancelled, "Charge", Price), new(_cancelled, "Refund", Price)]);

        AssertOne(Check().Doubled, Check());
    }

    [Fact]
    public void One_key_with_two_orders_is_doubled()
    {
        var second = Guid.NewGuid();
        _accepted.Add(new("b", second));
        _orders.Add(new(second, "b", "Cancelled", Price, _now, _now));

        AssertOne(Check().Doubled, Check());
    }

    [Fact]
    public void A_confirmed_order_nobody_paid_for_is_wrong()
    {
        _ledger.RemoveAt(0);

        AssertOne(Check().Wrong, Check());
    }

    [Fact]
    public void A_confirmed_order_without_stock_is_wrong()
    {
        _reservations[0] = new(_confirmed, "Rejected");

        AssertOne(Check().Wrong, Check());
    }

    [Fact]
    public void A_cancelled_order_that_kept_the_money_is_wrong()
    {
        _ledger.RemoveAt(2);

        AssertOne(Check().Wrong, Check());
    }

    [Fact]
    public void A_cancelled_order_that_kept_its_stock_is_wrong()
    {
        _reservations[1] = new(_cancelled, "Reserved");
        _reserved.Add(new(_cancelled, "MUG-BLUE", 1));
        _shelf["MUG-BLUE"] = 7;

        AssertOne(Check().Wrong, Check());
    }

    [Theory]
    [InlineData(6)]
    [InlineData(9)]
    public void Stock_taken_or_given_back_twice_is_wrong(int left)
    {
        _shelf["MUG-BLUE"] = left;

        AssertOne(Check().Wrong, Check());
    }
}
