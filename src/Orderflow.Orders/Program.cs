using Orderflow.Messaging;
using Orderflow.Messaging.Contracts;
using Orderflow.Orders.Api;
using Orderflow.Orders.Data;
using Orderflow.Orders.Handlers;

var builder = WebApplication.CreateBuilder(args);

builder.AddTracing("orders");
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddDatabase<OrdersDbContext>("Orders");
builder.Services.AddOutbox<OrdersDbContext>(builder.Configuration);
builder.Services.AddInbox<OrdersDbContext>(builder.Configuration, "orders", inbox => inbox
    .Handle<PaymentTaken, HearAnswer>()
    .Handle<PaymentDeclined, HearAnswer>()
    .Handle<StockReserved, HearAnswer>()
    .Handle<StockRejected, HearAnswer>());

builder.Services.AddScoped<PlaceOrder>();
builder.Services.AddProblemDetails();

var app = builder.Build();

await app.MigrateDatabaseAsync<OrdersDbContext>();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapOrders();

app.Run();
