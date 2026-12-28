using Microsoft.EntityFrameworkCore;

using Npgsql;

using Orderflow.Messaging;
using Orderflow.Orders.Api;
using Orderflow.Orders.Data;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContextFactory<OrdersDbContext>((services, options) => options
    .UseNpgsql(ConnectionString(services.GetRequiredService<IConfiguration>()))
    .UseSnakeCaseNamingConvention());
builder.Services.AddOutbox<OrdersDbContext>(builder.Configuration);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<PlaceOrder>();
builder.Services.AddProblemDetails();

var app = builder.Build();

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await using var db = await app.Services.GetRequiredService<IDbContextFactory<OrdersDbContext>>().CreateDbContextAsync();
    await db.Database.MigrateAsync();
}

app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapOrders();

app.Run();

// GSS encryption is turned off: Npgsql would otherwise try Kerberos first, which the aspnet image doesn't have.
static string ConnectionString(IConfiguration configuration) => new NpgsqlConnectionStringBuilder(
    configuration.GetConnectionString("Orders")
        ?? throw new InvalidOperationException("Set ConnectionStrings:Orders to a PostgreSQL connection string."))
{
    GssEncryptionMode = GssEncryptionMode.Disable,
}.ConnectionString;
