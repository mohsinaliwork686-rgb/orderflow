using Azure.Messaging.ServiceBus;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Orderflow.Messaging.Outbox;

namespace Orderflow.Messaging;

public static class MessagingSetup
{
    /// <summary>Adds the outbox of a service whose context is registered with AddDbContextFactory.</summary>
    public static IServiceCollection AddOutbox<TContext>(this IServiceCollection services, IConfiguration configuration)
        where TContext : DbContext, IOutboxContext
    {
        services.AddServiceBus(configuration);
        services.Configure<OutboxOptions>(configuration.GetSection(OutboxOptions.Section));
        services.AddSingleton<IMessagePublisher, ServiceBusPublisher>();
        services.AddSingleton<OutboxSignal>();
        services.AddSingleton<OutboxDispatcher<TContext>>();
        if (configuration.GetValue($"{OutboxOptions.Section}:{nameof(OutboxOptions.Enabled)}", true))
        {
            services.AddHostedService<OutboxWorker<TContext>>();
        }

        return services;
    }

    /// <summary>One client, and so one connection, per process. It connects when it is first used, not here.</summary>
    private static void AddServiceBus(this IServiceCollection services, IConfiguration configuration) =>
        services.AddSingleton(_ => new ServiceBusClient(
            configuration.GetConnectionString("ServiceBus")
                ?? throw new InvalidOperationException("Set ConnectionStrings:ServiceBus to a Service Bus connection string."),
            new ServiceBusClientOptions
            {
                // The defaults can keep trying for minutes. The outbox tries again by itself, and holds a database
                // transaction open meanwhile, so a send should fail soon.
                RetryOptions = { TryTimeout = TimeSpan.FromSeconds(10), MaxRetries = 1 },
            }));
}
