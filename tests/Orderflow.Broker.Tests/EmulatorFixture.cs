using Azure.Messaging.ServiceBus;

using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Networks;

using Orderflow.Testing;

using Testcontainers.MsSql;
using Testcontainers.ServiceBus;

[assembly: AssemblyFixture(typeof(Orderflow.Broker.Tests.EmulatorFixture))]
[assembly: AssemblyFixture(typeof(PostgresFixture))]

namespace Orderflow.Broker.Tests;

/// <summary>Microsoft's Service Bus emulator, with the same topics as compose.yaml.</summary>
public sealed class EmulatorFixture : IAsyncLifetime
{
    /// <summary>For test classes that use its one set of topics, and so can't run at the same time.</summary>
    public const string OneAtATime = "emulator";

    private const string SqlServer = "servicebus-sql";

    private readonly INetwork _network;
    private readonly MsSqlContainer _sql;
    private readonly ServiceBusContainer _emulator;

    /// <summary>The same two images as compose.yaml. Left alone, Testcontainers would download another SQL Server, 2 GB of it.</summary>
    public EmulatorFixture()
    {
        _network = new NetworkBuilder().Build();
        _sql = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
            .WithNetwork(_network)
            .WithNetworkAliases(SqlServer)
            .WithEnvironment("MSSQL_MEMORY_LIMIT_MB", "1024")
            .Build();
        _emulator = new ServiceBusBuilder("mcr.microsoft.com/azure-messaging/servicebus-emulator:2.0.1")
            .WithAcceptLicenseAgreement(true)
            .WithMsSqlContainer(_network, _sql, SqlServer)
            .WithConfig(Path.Combine(AppContext.BaseDirectory, "config.json"))
            .Build();
    }

    public ServiceBusClient Client { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await _emulator.StartAsync();
        Client = new ServiceBusClient(_emulator.GetConnectionString());
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await _emulator.DisposeAsync();
        await _sql.DisposeAsync();
        await _network.DisposeAsync();
    }
}
