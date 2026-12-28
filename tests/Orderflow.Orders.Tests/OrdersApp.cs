using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

using Npgsql;

using Orderflow.Orders.Data;

using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(Orderflow.Orders.Tests.PostgresFixture))]

namespace Orderflow.Orders.Tests;

/// <summary>One real PostgreSQL for the whole run. Each test gets the service on a database of its own.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public async ValueTask InitializeAsync() => await _postgres.StartAsync();

    public async ValueTask DisposeAsync() => await _postgres.DisposeAsync();

    /// <summary>The service creates and migrates the database as it starts, as it does in production.</summary>
    public OrdersApp NewApp()
    {
        var database = "test_" + Guid.NewGuid().ToString("N");
        var app = new OrdersApp(new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = database }.ConnectionString);
        _ = app.Server;
        return app;
    }
}

public sealed class OrdersApp(string connectionString) : WebApplicationFactory<Program>
{
    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));

    public OrdersDbContext Db() => Services.GetRequiredService<IDbContextFactory<OrdersDbContext>>().CreateDbContext();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Orders", connectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");

        // No broker here. Taking an order must work without one, and these tests would fail if it needed it.
        builder.UseSetting("Outbox:Enabled", "false");
        builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(Clock));
    }
}
