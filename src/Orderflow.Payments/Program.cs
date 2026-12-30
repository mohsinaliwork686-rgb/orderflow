using Microsoft.EntityFrameworkCore;

using Orderflow.Messaging;
using Orderflow.Messaging.Contracts;
using Orderflow.Payments.Data;
using Orderflow.Payments.Handlers;
using Orderflow.Payments.Provider;

var builder = WebApplication.CreateBuilder(args);

builder.AddTracing("payments");
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddDatabase<PaymentsDbContext>("Payments");
builder.Services.AddOutbox<PaymentsDbContext>(builder.Configuration);
builder.Services.AddInbox<PaymentsDbContext>(builder.Configuration, "payments", inbox => inbox
    .Handle<OrderPlaced, TakePayment>()
    .Handle<OrderCancelled, GiveMoneyBack>());

// The outside company that moves the money. It has a database of its own, which this service never looks into.
builder.Services.AddDatabase<LedgerDbContext>("Provider");
builder.Services.AddSingleton<IPaymentProvider, FakePaymentProvider>();
builder.Services.Configure<ProviderOptions>(builder.Configuration.GetSection(ProviderOptions.Section));

builder.Services.AddProblemDetails();

var app = builder.Build();

await app.MigrateDatabaseAsync<PaymentsDbContext>();
await app.MigrateDatabaseAsync<LedgerDbContext>();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/payments/{orderId:guid}", async (Guid orderId, PaymentsDbContext db, CancellationToken cancellationToken) =>
    await db.Payments.AsNoTracking().SingleOrDefaultAsync(p => p.OrderId == orderId, cancellationToken) is { } payment
        ? Results.Ok(new { payment.OrderId, Status = payment.Status.ToString().ToLowerInvariant(), payment.AmountCents, payment.Reason })
        : Results.NotFound());

app.Run();
