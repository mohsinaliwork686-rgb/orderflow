namespace Orderflow.Stock.Data;

/// <summary>How many of a product nobody has reserved yet.</summary>
public sealed class StockItem
{
    public required string Sku { get; init; }

    public required int Available { get; set; }
}

/// <summary>What is on the shelf on the first day. The products are the ones in the catalogue of Orders.</summary>
public static class FirstDelivery
{
    public static readonly StockItem[] Items =
    [
        New("BEANS-DARK", 1000),
        New("BEANS-LIGHT", 1000),
        New("FILTER-100", 1000),
        New("GRINDER-HAND", 5),
        New("KETTLE-STEEL", 1000),
        New("MUG-BLUE", 1000),
        New("MUG-WHITE", 1000),
        New("POT-GLASS", 1000),
        New("PRESS-1L", 1000),
        New("SCALE-POCKET", 1000),
        New("TEA-BLACK", 1000),
        New("TEA-GREEN", 1000),
    ];

    private static StockItem New(string sku, int available) => new() { Sku = sku, Available = available };
}
