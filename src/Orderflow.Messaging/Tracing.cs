using System.Diagnostics;

using Azure.Messaging.ServiceBus;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Orderflow.Messaging;

/// <summary>
/// Follows an order through all the services. Its trace is saved with each message in the outbox and sent along, so what
/// handles the message joins the same trace, however long the message waited.
/// </summary>
public static class Tracing
{
    /// <summary>The message property with the trace, named and written as in W3C Trace Context.</summary>
    public const string Property = "traceparent";

    public const string SourceName = "Orderflow.Messaging";

    private static readonly ActivitySource _source = new(SourceName);

    /// <summary>The trace this code runs in, as it is saved with a message. Null if nobody is recording.</summary>
    public static string? Current => Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.Id : null;

    /// <summary>Sends traces to OTEL_EXPORTER_OTLP_ENDPOINT, or does nothing if that isn't set.</summary>
    public static void AddTracing(this IHostApplicationBuilder builder, string service)
    {
        if (string.IsNullOrEmpty(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            return;
        }

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(service))
            .WithTracing(tracing => tracing
                .AddSource(SourceName)
                .AddAspNetCoreInstrumentation(options => options.Filter = request => request.Request.Path != "/health")
                .AddOtlpExporter());
    }

    /// <summary>A message without a trace, or with one that can't be read, starts a trace of its own.</summary>
    internal static Activity? StartHandling(ServiceBusReceivedMessage message)
    {
        ActivityContext.TryParse(message.ApplicationProperties.GetValueOrDefault(Property) as string, null, isRemote: true, out var sender);
        var activity = _source.StartActivity($"handle {message.Subject}", ActivityKind.Consumer, sender);
        activity?.SetTag("messaging.system", "servicebus");
        activity?.SetTag("messaging.message.id", message.MessageId);
        activity?.SetTag("messaging.servicebus.message.delivery_count", message.DeliveryCount);
        activity?.SetTag("order.id", message.CorrelationId);
        return activity;
    }
}
