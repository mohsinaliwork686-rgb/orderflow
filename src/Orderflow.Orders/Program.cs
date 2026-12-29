using Orderflow.Messaging;
using Orderflow.Orders.Api;
using Orderflow.Orders.Data;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddDatabase<OrdersDbContext>("Orders");
builder.Services.AddOutbox<OrdersDbContext>(builder.Configuration);

builder.Services.AddScoped<PlaceOrder>();
builder.Services.AddProblemDetails();

var app = builder.Build();

await app.MigrateDatabaseAsync<OrdersDbContext>();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapOrders();

app.Run();
