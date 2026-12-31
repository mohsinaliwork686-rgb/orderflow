using Azure.Core;
using Azure.Messaging.ServiceBus;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using Orderflow.Testing;

namespace Orderflow.Messaging.Tests;

/// <summary>In Azure there are no passwords. A token stands in for the database's, which is all PostgreSQL sees of it.</summary>
public sealed class AzureIdentityTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Without_a_password_the_database_gets_a_token()
    {
        var connection = new NpgsqlConnectionStringBuilder(postgres.NewDatabase());
        var identity = new FakeIdentity(connection.Password!);
        connection.Password = null;

        await using var services = Services(identity, ("ConnectionStrings:Test", connection.ConnectionString));
        await using var db = await NewContextAsync(services);

        Assert.True(await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken));
        Assert.All(identity.Asked, scope => Assert.Equal("https://ossrdbms-aad.database.windows.net/.default", scope));
        Assert.NotEmpty(identity.Asked);
    }

    [Fact]
    public async Task A_wrong_token_is_refused()
    {
        var connection = new NpgsqlConnectionStringBuilder(postgres.NewDatabase()) { Password = null };

        await using var services = Services(new FakeIdentity("wrong"), ("ConnectionStrings:Test", connection.ConnectionString));
        await using var db = await NewContextAsync(services);

        var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken));
        Assert.Equal(PostgresErrorCodes.InvalidPassword, error.SqlState);
    }

    [Fact]
    public async Task With_a_password_nobody_asks_for_a_token()
    {
        var identity = new FakeIdentity("wrong");

        await using var services = Services(identity, ("ConnectionStrings:Test", postgres.NewDatabase()));
        await using var db = await NewContextAsync(services);

        Assert.True(await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken));
        Assert.Empty(identity.Asked);
    }

    [Theory]
    [InlineData("ServiceBus:Address", "shop.servicebus.windows.net", "shop.servicebus.windows.net")]
    [InlineData("ConnectionStrings:ServiceBus", "Endpoint=sb://emulator;SharedAccessKeyName=a;SharedAccessKey=b;UseDevelopmentEmulator=true;", "emulator")]
    public async Task The_broker_is_found_by_its_address_or_by_a_connection_string(string setting, string value, string expected)
    {
        await using var services = Services(new FakeIdentity("token"), (setting, value));

        Assert.Equal(expected, services.GetRequiredService<ServiceBusClient>().FullyQualifiedNamespace);
    }

    [Fact]
    public async Task Without_either_the_error_says_what_to_set()
    {
        await using var services = Services(new FakeIdentity("token"));

        var error = Assert.Throws<InvalidOperationException>(services.GetRequiredService<ServiceBusClient>);
        Assert.Contains("ConnectionStrings:ServiceBus", error.Message);
        Assert.Contains("ServiceBus:Address", error.Message);
    }

    private static ServiceProvider Services(TokenCredential identity, params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(s => s.Key, s => (string?)s.Value))
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton(identity);
        services.AddServiceBus(configuration);
        services.AddDatabase<OutboxOnlyContext>("Test");
        return services.BuildServiceProvider();
    }

    private static Task<OutboxOnlyContext> NewContextAsync(ServiceProvider services) =>
        services.GetRequiredService<IDbContextFactory<OutboxOnlyContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken);

    private sealed class FakeIdentity(string token) : TokenCredential
    {
        public List<string> Asked { get; } = [];

        public override AccessToken GetToken(TokenRequestContext request, CancellationToken cancellationToken)
        {
            Asked.AddRange(request.Scopes);
            return new(token, DateTimeOffset.UtcNow.AddHours(1));
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext request, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(request, cancellationToken));
    }
}
