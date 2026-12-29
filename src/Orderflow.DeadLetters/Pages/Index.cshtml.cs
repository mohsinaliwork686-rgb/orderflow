using System.Text.Json;

using Azure.Messaging.ServiceBus;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

using Orderflow.Messaging.Contracts;

namespace Orderflow.DeadLetters.Pages;

public sealed class IndexModel(DeadLetterQueues queues) : PageModel
{
    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true };

    public ILookup<Subscription, DeadLetter> Messages { get; private set; } = Enumerable.Empty<DeadLetter>().ToLookup(m => m.Subscription);

    /// <summary>Why the broker couldn't be asked. Null when it could.</summary>
    public string? Unreachable { get; private set; }

    /// <summary>What the last button did, shown once.</summary>
    [TempData]
    public string? Notice { get; set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        try
        {
            Messages = (await queues.ListAsync(cancellationToken)).ToLookup(message => message.Subscription);
        }
        catch (ServiceBusException error)
        {
            Unreachable = error.Message;
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        }
    }

    public async Task<IActionResult> OnPostAsync(string topic, string service, long? number, CancellationToken cancellationToken)
    {
        var subscription = new Subscription(topic, service);
        if (!Subscription.All.Contains(subscription))
        {
            return NotFound();
        }

        Notice = await queues.SendAgainAsync(subscription, number, cancellationToken) switch
        {
            0 => "Nothing was sent. The message is no longer there.",
            1 => "1 message was sent again.",
            var sent => $"{sent} messages were sent again.",
        };
        return RedirectToPage();
    }

    /// <summary>A message can be here because its body isn't JSON, and then it is shown as it is.</summary>
    public static string Readable(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return JsonSerializer.Serialize(json, _indented);
        }
        catch (JsonException)
        {
            return body;
        }
    }
}
