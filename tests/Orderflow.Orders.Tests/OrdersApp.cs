using Orderflow.Orders.Data;
using Orderflow.Testing;

[assembly: AssemblyFixture(typeof(PostgresFixture))]

namespace Orderflow.Orders.Tests;

public sealed class OrdersApp(string connectionString) : ServiceApp<Program, OrdersDbContext>(("Orders", connectionString));

public static class OrdersAppSetup
{
    /// <summary>The service creates and migrates the database as it starts, as it does in production.</summary>
    public static OrdersApp NewApp(this PostgresFixture postgres)
    {
        var app = new OrdersApp(postgres.NewDatabase());
        _ = app.Server;
        return app;
    }
}
