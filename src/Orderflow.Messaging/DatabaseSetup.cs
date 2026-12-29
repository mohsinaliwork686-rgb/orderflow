using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

namespace Orderflow.Messaging;

/// <summary>The same database setup for every service.</summary>
public static class DatabaseSetup
{
    public static IServiceCollection AddDatabase<TContext>(this IServiceCollection services, string name)
        where TContext : DbContext => services.AddDbContextFactory<TContext>((provider, options) => options
            .UseNpgsql(ConnectionString(provider.GetRequiredService<IConfiguration>(), name))
            .UseSnakeCaseNamingConvention());

    /// <summary>Creates or updates the database, if Database:MigrateOnStartup is set.</summary>
    public static async Task MigrateDatabaseAsync<TContext>(this WebApplication app)
        where TContext : DbContext
    {
        if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
        {
            await using var db = await app.Services.GetRequiredService<IDbContextFactory<TContext>>().CreateDbContextAsync();
            await db.Database.MigrateAsync();
        }
    }

    // GSS encryption is turned off: Npgsql would otherwise try Kerberos first, which the aspnet image doesn't have.
    private static string ConnectionString(IConfiguration configuration, string name) => new NpgsqlConnectionStringBuilder(
        configuration.GetConnectionString(name)
            ?? throw new InvalidOperationException($"Set ConnectionStrings:{name} to a PostgreSQL connection string."))
    {
        GssEncryptionMode = GssEncryptionMode.Disable,
    }.ConnectionString;
}
