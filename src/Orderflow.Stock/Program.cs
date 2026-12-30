using Microsoft.EntityFrameworkCore;

using Orderflow.Messaging;
using Orderflow.Messaging.Contracts;
using Orderflow.Stock.Data;
using Orderflow.Stock.Handlers;

var builder = WebApplication.CreateBuilder(args);

builder.AddTracing("stock");
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddDatabase<StockDbContext>("Stock");
builder.Services.AddOutbox<StockDbContext>(builder.Configuration);
builder.Services.AddInbox<StockDbContext>(builder.Configuration, "stock", inbox => inbox
    .Handle<OrderPlaced, ReserveStock>()
    .Handle<OrderCancelled, ReleaseStock>());

builder.Services.AddProblemDetails();

var app = builder.Build();

await app.MigrateDatabaseAsync<StockDbContext>();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/stock", async (StockDbContext db, CancellationToken cancellationToken) =>
    await db.Items.AsNoTracking().OrderBy(i => i.Sku).ToListAsync(cancellationToken));

app.Run();
