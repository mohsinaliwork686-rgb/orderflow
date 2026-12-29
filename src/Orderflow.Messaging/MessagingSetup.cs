using Azure.Messaging.ServiceBus;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Inbox;
using Orderflow.Messaging.Outbox;

namespace Orderflow.Messaging;

public static class MessagingSetup
{
    /// <summary>Adds the outbox of a service whose context is registered with AddDatabase.</summary>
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

    /// <summary>
    /// Adds the inbox of a service that also has an outbox. <paramref name="service"/> is the name its subscriptions have.
    /// </summary>
    public static IServiceCollection AddInbox<TContext>(
        this IServiceCollection services, IConfiguration configuration, string service, Action<InboxBuilder> handle)
        where TContext : DbContext, IInboxContext, IOutboxContext
    {
        services.AddServiceBus(configuration);
        services.Configure<InboxOptions>(configuration.GetSection(InboxOptions.Section));
        var handlers = new MessageHandlers();
        handle(new InboxBuilder(services, handlers));
        services.AddSingleton(handlers);
        services.AddSingleton<InboxProcessor<TContext>>();
        if (configuration.GetValue($"{InboxOptions.Section}:{nameof(InboxOptions.Enabled)}", true))
        {
            Subscription[] subscriptions = [.. handlers.Topics.Select(topic => new Subscription(topic, service))];
            services.AddSingleton<IHostedService>(provider =>
                ActivatorUtilities.CreateInstance<InboxWorker<TContext>>(provider, (IReadOnlyList<Subscription>)subscriptions));
        }

        return services;
    }

    /// <summary>One client, and so one connection, per process. It connects when it is first used, not here.</summary>
    public static void AddServiceBus(this IServiceCollection services, IConfiguration configuration) =>
        services.TryAddSingleton(_ => new ServiceBusClient(
            configuration.GetConnectionString("ServiceBus")
                ?? throw new InvalidOperationException("Set ConnectionStrings:ServiceBus to a Service Bus connection string."),
            new ServiceBusClientOptions
            {
                // The defaults can keep trying for minutes. The outbox tries again by itself, and holds a database
                // transaction open meanwhile, so a send should fail soon.
                RetryOptions = { TryTimeout = TimeSpan.FromSeconds(10), MaxRetries = 1 },
            }));
}

public sealed class InboxBuilder(IServiceCollection services, MessageHandlers handlers)
{
    public InboxBuilder Handle<TMessage, THandler>()
        where TMessage : class, IMessage
        where THandler : class, IMessageHandler<TMessage>
    {
        handlers.Add<TMessage>();
        services.AddScoped<IMessageHandler<TMessage>, THandler>();
        return this;
    }
}
