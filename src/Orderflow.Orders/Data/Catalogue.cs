namespace Orderflow.Orders.Data;

/// <summary>The made-up shop: a dozen things for tea and coffee.</summary>
public static class Catalogue
{
    public static readonly Product[] Products =
    [
        New("BEANS-DARK", "Dark roast beans, 1 kg", 1890),
        New("BEANS-LIGHT", "Light roast beans, 1 kg", 1990),
        New("FILTER-100", "Paper filters, 100", 450),
        New("GRINDER-HAND", "Hand grinder", 7900),
        New("KETTLE-STEEL", "Steel gooseneck kettle", 6400),
        New("MUG-BLUE", "Blue mug", 1250),
        New("MUG-WHITE", "White mug", 1150),
        New("POT-GLASS", "Glass teapot", 3400),
        New("PRESS-1L", "French press, 1 litre", 2950),
        New("SCALE-POCKET", "Pocket scale", 2200),
        New("TEA-BLACK", "Black tea, 100 g", 590),
        New("TEA-GREEN", "Green tea, 100 g", 650),
    ];

    private static Product New(string sku, string name, long priceCents) => new() { Sku = sku, Name = name, PriceCents = priceCents };
}
