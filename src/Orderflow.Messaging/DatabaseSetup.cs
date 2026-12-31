using Azure.Core;

using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

namespace Orderflow.Messaging;

/// <summary>The same database setup for every service.</summary>
public static class DatabaseSetup
{
    private static readonly TokenRequestContext _azurePostgres = new(["https://ossrdbms-aad.database.windows.net/.default"]);

    /// <summary>
    /// If the connection string has no password, the service signs in with its Azure identity: a token takes the
    /// password's place. The credential keeps it and gets a new one in time, so asking for each connection is cheap.
    /// </summary>
    public static IServiceCollection AddDatabase<TContext>(this IServiceCollection services, string name)
        where TContext : DbContext
    {
        services.AddAzureIdentity();
        services.AddSingleton(new ConnectionName<TContext>(name));
        return services.AddDbContextFactory<TContext>((provider, options) =>
        {
            var connection = Connection(provider.GetRequiredService<IConfiguration>(), name);
            options.UseSnakeCaseNamingConvention().UseNpgsql(
                connection.ConnectionString, npgsql => npgsql.ConfigureDataSource(source => SignIn(source, connection, provider)));
        });
    }

    /// <summary>Creates or updates the database, if Database:MigrateOnStartup is set.</summary>
    public static async Task MigrateDatabaseAsync<TContext>(this WebApplication app)
        where TContext : DbContext
    {
        if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
        {
            await app.Services.MigrateDatabaseAsync<TContext>(CancellationToken.None);
        }
    }

    /// <summary>
    /// One copy of the service at a time. Copies that start together would otherwise create the same database, or run the
    /// same migration, at the same moment, and all but one would stop with an error.
    /// </summary>
    public static async Task MigrateDatabaseAsync<TContext>(this IServiceProvider services, CancellationToken cancellationToken)
        where TContext : DbContext
    {
        // The lock has to be in a database that is always there. PostgreSQL lets go of it when this connection closes.
        var connection = Connection(
            services.GetRequiredService<IConfiguration>(), services.GetRequiredService<ConnectionName<TContext>>().Name);
        var database = connection.Database!;
        connection.Database = "postgres";
        var source = new NpgsqlDataSourceBuilder(connection.ConnectionString);
        SignIn(source, connection, services);
        await using var server = source.Build();
        await using var held = await server.OpenConnectionAsync(cancellationToken);
        await using var takeLock = new NpgsqlCommand("SELECT pg_advisory_lock(hashtextextended($1, 0))", held)
        {
            Parameters = { new() { Value = database } },
            CommandTimeout = 0,
        };
        await takeLock.ExecuteNonQueryAsync(cancellationToken);

        await using var db = await services.GetRequiredService<IDbContextFactory<TContext>>().CreateDbContextAsync(cancellationToken);
        await db.Database.MigrateAsync(cancellationToken);
    }

    private static void SignIn(NpgsqlDataSourceBuilder source, NpgsqlConnectionStringBuilder connection, IServiceProvider services)
    {
        if (connection.Password is null)
        {
            var identity = services.GetRequiredService<TokenCredential>();
            source.UsePasswordProvider(
                _ => identity.GetToken(_azurePostgres, CancellationToken.None).Token,
                async (_, cancellationToken) => (await identity.GetTokenAsync(_azurePostgres, cancellationToken)).Token);
        }
    }

    // GSS encryption is turned off: Npgsql would otherwise try Kerberos first, which the aspnet image doesn't have.
    private static NpgsqlConnectionStringBuilder Connection(IConfiguration configuration, string name) => new(
        configuration.GetConnectionString(name)
            ?? throw new InvalidOperationException($"Set ConnectionStrings:{name} to a PostgreSQL connection string."))
    {
        GssEncryptionMode = GssEncryptionMode.Disable,
    };

    private sealed record ConnectionName<TContext>(string Name);
}
