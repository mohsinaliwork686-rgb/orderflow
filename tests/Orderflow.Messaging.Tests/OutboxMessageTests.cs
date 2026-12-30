using System.Diagnostics;
using System.Text.Json;

using Orderflow.Messaging.Contracts;
using Orderflow.Messaging.Outbox;

namespace Orderflow.Messaging.Tests;

public sealed class OutboxMessageTests
{
    private static readonly OrderPlaced _placed = new(Guid.NewGuid(), 3150, [new("MUG-BLUE", 2), new("TEA-GREEN", 1)]);

    [Fact]
    public void A_row_carries_the_topic_the_type_and_the_order()
    {
        var now = DateTimeOffset.UtcNow;

        var message = OutboxMessage.From(_placed, now);

        Assert.Equal(("orders", "order.placed"), (message.Topic, message.Type));
        Assert.Equal(_placed.OrderId, message.OrderId);
        Assert.Equal(now, message.CreatedAt);
        Assert.Null(message.SentAt);
    }

    /// <summary>Services are deployed one at a time, so this exact text is a promise to the others.</summary>
    [Fact]
    public void The_body_is_plain_json_with_these_names()
    {
        var body = OutboxMessage.From(_placed, DateTimeOffset.UtcNow).Body;

        Assert.Equal(
            $$"""{"orderId":"{{_placed.OrderId}}","totalCents":3150,"items":[{"sku":"MUG-BLUE","quantity":2},{"sku":"TEA-GREEN","quantity":1}]}""",
            body);
        Assert.Equivalent(_placed, JsonSerializer.Deserialize<OrderPlaced>(body, JsonSerializerOptions.Web), strict: true);
    }

    [Fact]
    public void On_the_broker_it_keeps_its_id_type_and_order()
    {
        var message = OutboxMessage.From(_placed, DateTimeOffset.UtcNow);

        var sent = ServiceBusPublisher.ToServiceBus(message);

        Assert.Equal(message.Id.ToString(), sent.MessageId);
        Assert.Equal("order.placed", sent.Subject);
        Assert.Equal(_placed.OrderId.ToString(), sent.CorrelationId);
        Assert.Equal("application/json", sent.ContentType);
        Assert.Equal(message.Body, sent.Body.ToString());
    }

    [Fact]
    public void It_takes_the_trace_it_was_saved_in_along_to_the_broker()
    {
        using var request = new Activity("a request").SetIdFormat(ActivityIdFormat.W3C).Start();
        var message = OutboxMessage.From(_placed, DateTimeOffset.UtcNow);
        request.Stop();

        Assert.Equal(request.Id, ServiceBusPublisher.ToServiceBus(message).ApplicationProperties[Tracing.Property]);
    }

    [Fact]
    public void Without_a_trace_it_takes_none_along()
    {
        Activity.Current = null;

        Assert.Empty(ServiceBusPublisher.ToServiceBus(OutboxMessage.From(_placed, DateTimeOffset.UtcNow)).ApplicationProperties);
    }
}
