namespace Orderflow.Chaos;

/// <param name="Lost">Orders the shop said yes to, and never finished.</param>
/// <param name="Doubled">Orders charged more than once, and keys that became two orders.</param>
/// <param name="Wrong">Finished orders whose money or stock doesn't fit how they ended, and products whose count is off.</param>
public sealed record Findings(IReadOnlyList<string> Lost, IReadOnlyList<string> Doubled, IReadOnlyList<string> Wrong)
{
    public IEnumerable<string> All => [.. Lost, .. Doubled, .. Wrong];
}

public static class Audit
{
    public static Findings Check(IReadOnlyCollection<Accepted> accepted, IReadOnlyDictionary<string, int> shelfBefore, Books books)
    {
        List<string> lost = [], doubled = [], wrong = [];
        var orders = books.Orders.ToDictionary(order => order.Id);
        var ledger = books.Ledger.ToLookup(line => line.OrderId);
        var reservations = books.Reservations.ToDictionary(reservation => reservation.OrderId, reservation => reservation.Status);

        lost.AddRange(accepted.Select(answer => answer.OrderId).Distinct()
            .Where(id => !orders.ContainsKey(id))
            .Select(id => $"{id}: accepted, and not in the database"));
        doubled.AddRange(accepted.GroupBy(answer => answer.Key)
            .Where(key => key.Select(answer => answer.OrderId).Distinct().Count() > 1)
            .Select(key => $"{key.Key}: one key, and more than one order"));
        doubled.AddRange(ledger
            .Where(lines => lines.Count(line => line.Kind == "Charge") > 1)
            .Select(lines => $"{lines.Key}: charged {lines.Count(line => line.Kind == "Charge")} times"));

        foreach (var order in books.Orders)
        {
            var charges = ledger[order.Id].Where(line => line.Kind == "Charge").ToList();
            var kept = charges.Sum(line => line.AmountCents) - ledger[order.Id].Where(line => line.Kind == "Refund").Sum(line => line.AmountCents);
            var stock = reservations.GetValueOrDefault(order.Id, "none");
            switch (order.Status)
            {
                case "Pending":
                    lost.Add($"{order.Id}: still pending");
                    break;
                case "Confirmed" when kept != order.TotalCents && charges.Count <= 1:
                    wrong.Add($"{order.Id}: confirmed for {order.TotalCents} cents, and {kept} were taken");
                    break;
                case "Confirmed" when stock != "Reserved":
                    wrong.Add($"{order.Id}: confirmed, and its stock is {stock}");
                    break;
                case "Cancelled" when kept != 0:
                    wrong.Add($"{order.Id}: cancelled, and {kept} cents were kept");
                    break;
                case "Cancelled" when stock == "Reserved":
                    wrong.Add($"{order.Id}: cancelled, and its stock is still put aside");
                    break;
            }
        }

        // Stock that was taken twice for one order, or given back twice, shows up here.
        var putAside = books.Reserved.GroupBy(line => line.Sku).ToDictionary(lines => lines.Key, lines => lines.Sum(line => line.Quantity));
        wrong.AddRange(shelfBefore
            .Select(item => (Sku: item.Key, Expected: item.Value - putAside.GetValueOrDefault(item.Key), Actual: books.Shelf.GetValueOrDefault(item.Key)))
            .Where(item => item.Actual != item.Expected)
            .Select(item => $"{item.Sku}: {item.Actual} on the shelf, and it should be {item.Expected}"));

        return new Findings(lost, doubled, wrong);
    }
}
