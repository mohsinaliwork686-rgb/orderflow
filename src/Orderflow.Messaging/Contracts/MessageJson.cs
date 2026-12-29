using System.Text.Json;

namespace Orderflow.Messaging.Contracts;

public static class MessageJson
{
    /// <summary>A message with a part missing can't be read at all. The default is to fill in a zero, also for an amount.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };
}
