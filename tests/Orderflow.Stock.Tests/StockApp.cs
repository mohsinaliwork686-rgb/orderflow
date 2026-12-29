using Microsoft.EntityFrameworkCore;

using Orderflow.Stock.Data;
using Orderflow.Testing;

[assembly: AssemblyFixture(typeof(PostgresFixture))]

namespace Orderflow.Stock.Tests;

public sealed class StockApp(string connectionString) : ServiceApp<Program, StockDbContext>(("Stock", connectionString))
{
    public async Task<int> AvailableAsync(string sku)
    {
        await using var db = Db();
        return (await db.Items.SingleAsync(i => i.Sku == sku, TestContext.Current.CancellationToken)).Available;
    }

    public async Task SetAvailableAsync(string sku, int available)
    {
        await using var db = Db();
        await db.Items.Where(i => i.Sku == sku)
            .ExecuteUpdateAsync(i => i.SetProperty(x => x.Available, available), TestContext.Current.CancellationToken);
    }

    public async Task<Reservation> ReservationAsync(Guid orderId)
    {
        await using var db = Db();
        return await db.Reservations.SingleAsync(r => r.OrderId == orderId, TestContext.Current.CancellationToken);
    }
}

public static class StockAppSetup
{
    public static StockApp NewApp(this PostgresFixture postgres)
    {
        var app = new StockApp(postgres.NewDatabase());
        _ = app.Server;
        return app;
    }
}
