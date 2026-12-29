using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

using Orderflow.Orders.Data;

namespace Orderflow.Orders.Api;

public sealed record PlaceOrderRequest(IReadOnlyList<BasketLine?>? Lines);

public sealed record BasketLine(string Sku, int Quantity);

/// <param name="CancelReason">Null unless the order was cancelled.</param>
public sealed record OrderResponse(
    Guid Id, string Status, string? CancelReason, long TotalCents, DateTimeOffset PlacedAt, IReadOnlyList<OrderLineResponse> Lines)
{
    public static OrderResponse From(Order order) => new(
        order.Id,
        order.Status.ToString().ToLowerInvariant(),
        order.CancelReason,
        order.TotalCents,
        order.PlacedAt,
        [.. order.Lines.OrderBy(l => l.Number).Select(l => new OrderLineResponse(l.Sku, l.Quantity, l.UnitPriceCents))]);
}

public sealed record OrderLineResponse(string Sku, int Quantity, long UnitPriceCents);

public sealed record ProductResponse(string Sku, string Name, long PriceCents);

public static class OrderEndpoints
{
    public const string KeyHeader = "Idempotency-Key";

    /// <summary>Says that this is the answer to an earlier request with the same key, and no new order was made.</summary>
    public const string RepeatedHeader = "Idempotency-Replayed";

    public const int MostLines = 50;

    public const int MostOfOneProduct = 100;

    public static void MapOrders(this IEndpointRouteBuilder app)
    {
        app.MapGet("/products", ListProductsAsync);
        app.MapPost("/orders", PlaceAsync);
        app.MapGet("/orders/{id:guid}", GetAsync);
    }

    private static async Task<Ok<List<ProductResponse>>> ListProductsAsync(OrdersDbContext db, CancellationToken cancellationToken) =>
        TypedResults.Ok(await db.Products
            .OrderBy(p => p.Sku)
            .Select(p => new ProductResponse(p.Sku, p.Name, p.PriceCents))
            .ToListAsync(cancellationToken));

    private static async Task<Results<Accepted<OrderResponse>, ValidationProblem, ProblemHttpResult>> PlaceAsync(
        [FromHeader(Name = KeyHeader)] string? key,
        PlaceOrderRequest request,
        PlaceOrder placeOrder,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        if (Check(key, request) is { Count: > 0 } errors)
        {
            return TypedResults.ValidationProblem(errors);
        }

        switch (await placeOrder.HandleAsync(key!, [.. request.Lines!.Select(line => line!)], cancellationToken))
        {
            case PlaceOrderResult.Accepted accepted:
                if (accepted.Repeated)
                {
                    response.Headers[RepeatedHeader] = "true";
                }

                return TypedResults.Accepted($"/orders/{accepted.Order.Id}", OrderResponse.From(accepted.Order));

            case PlaceOrderResult.UnknownProducts unknown:
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["lines"] = [$"Not in the catalogue: {string.Join(", ", unknown.Skus)}."],
                });

            default:
                return TypedResults.Problem(
                    $"This {KeyHeader} was already used for an order with a different basket. A new order needs a new key.",
                    statusCode: StatusCodes.Status422UnprocessableEntity);
        }
    }

    private static async Task<Results<Ok<OrderResponse>, NotFound>> GetAsync(Guid id, OrdersDbContext db, CancellationToken cancellationToken) =>
        await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == id, cancellationToken) is { } order
            ? TypedResults.Ok(OrderResponse.From(order))
            : TypedResults.NotFound();

    private static Dictionary<string, string[]> Check(string? key, PlaceOrderRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(key))
        {
            errors[KeyHeader] = ["Send a key of your own for each order, and the same one when you retry. Without it, a retry could be charged twice."];
        }
        else if (key.Length > 255)
        {
            errors[KeyHeader] = ["At most 255 characters."];
        }

        var lines = request.Lines ?? [];
        if (lines.Count is 0 or > MostLines)
        {
            errors["lines"] = [$"An order has 1 to {MostLines} lines."];
        }
        else if (lines.Any(line => line is null || !IsSku(line.Sku) || line.Quantity is < 1 or > MostOfOneProduct))
        {
            errors["lines"] = [$"Each line needs a sku and a quantity from 1 to {MostOfOneProduct}."];
        }
        else if (lines.DistinctBy(line => line!.Sku).Count() < lines.Count)
        {
            errors["lines"] = ["Each product can be on one line only."];
        }

        return errors;
    }

    /// <summary>A control character can't be in the catalogue, and PostgreSQL refuses a zero byte with an error.</summary>
    private static bool IsSku(string? sku) => !string.IsNullOrWhiteSpace(sku) && sku.Length <= 40 && !sku.Any(char.IsControl);
}
