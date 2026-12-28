using System.Security.Cryptography;
using System.Text;

using Microsoft.EntityFrameworkCore;

using Npgsql;

using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Outbox;
using Orderflow.Orders.Data;

namespace Orderflow.Orders.Api;

public abstract record PlaceOrderResult
{
    public sealed record Accepted(Order Order, bool Repeated) : PlaceOrderResult;

    public sealed record KeyUsedForAnotherBasket : PlaceOrderResult;

    public sealed record UnknownProducts(IReadOnlyList<string> Skus) : PlaceOrderResult;
}

/// <summary>Takes an order once, however many times it is asked to.</summary>
public sealed class PlaceOrder(OrdersDbContext db, OutboxSignal outbox, TimeProvider clock)
{
    public async Task<PlaceOrderResult> HandleAsync(string key, IReadOnlyList<BasketLine> basket, CancellationToken cancellationToken)
    {
        var hash = Hash(basket);
        if (await FindAsync(key, cancellationToken) is { } earlier)
        {
            return Repeat(earlier, hash);
        }

        var skus = basket.Select(line => line.Sku).ToList();
        var products = await db.Products.AsNoTracking().Where(p => skus.Contains(p.Sku)).ToDictionaryAsync(p => p.Sku, cancellationToken);
        if (products.Count < skus.Count)
        {
            return new PlaceOrderResult.UnknownProducts([.. skus.Where(sku => !products.ContainsKey(sku))]);
        }

        var now = clock.GetUtcNow();
        var order = Order.Place(key, hash, basket.Select(line => (products[line.Sku], line.Quantity)), now);
        var message = new OrderPlaced(order.Id, order.TotalCents, [.. order.Lines.Select(line => new OrderedItem(line.Sku, line.Quantity))]);

        // The order and its message, in one transaction. From here on nothing can happen to one without the other.
        db.Orders.Add(order);
        db.Outbox.Add(OutboxMessage.From(message, now));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: OrdersDbContext.IdempotencyIndex,
        })
        {
            // Another request with this key was saved between the look above and this save. That one is the order.
            db.ChangeTracker.Clear();
            return Repeat(await FindAsync(key, cancellationToken) ?? throw new InvalidOperationException("The order for this key has gone.", error), hash);
        }

        outbox.Wake();
        return new PlaceOrderResult.Accepted(order, Repeated: false);
    }

    private static PlaceOrderResult Repeat(Order order, string hash) => order.BasketHash == hash
        ? new PlaceOrderResult.Accepted(order, Repeated: true)
        : new PlaceOrderResult.KeyUsedForAnotherBasket();

    private Task<Order?> FindAsync(string key, CancellationToken cancellationToken) =>
        db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.IdempotencyKey == key, cancellationToken);

    /// <summary>The same products and quantities give the same hash, whatever sequence they were listed in.</summary>
    private static string Hash(IEnumerable<BasketLine> basket) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join('\n', basket.OrderBy(line => line.Sku, StringComparer.Ordinal).Select(line => $"{line.Sku} {line.Quantity}")))));
}
