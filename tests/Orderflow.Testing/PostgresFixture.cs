using Npgsql;

using Testcontainers.PostgreSql;

using Xunit;

namespace Orderflow.Testing;

/// <summary>One real PostgreSQL for the whole run, and a database of its own for each test.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine")
        .WithCommand("-c", "max_connections=500") // Every test keeps its own open.
        .Build();

    public async ValueTask InitializeAsync() => await _postgres.StartAsync();

    public async ValueTask DisposeAsync() => await _postgres.DisposeAsync();

    /// <summary>For a database that doesn't exist yet.</summary>
    public string NewDatabase() => new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString())
    {
        Database = "test_" + Guid.NewGuid().ToString("N"),
    }.ConnectionString;
}
