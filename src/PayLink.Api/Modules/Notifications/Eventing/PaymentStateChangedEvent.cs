using System.Text.Json;
using System.Text.Json.Serialization;
using PayLink.Api.Payments;

namespace PayLink.Api.Modules.Notifications.Eventing;

/// <summary>
/// The message that travels on the broker when a payment changes state.
/// It carries no phone number or other personal data: the consumer looks the customer up itself.
/// </summary>
public sealed record PaymentStateChangedEvent(
    Guid EventId,
    Guid PaymentId,
    string PaymentReference,
    Guid CustomerAccountId,
    string BillerCode,
    PaymentState State,
    decimal Amount,
    decimal Fee,
    decimal Total,
    string? Reason,
    DateTime OccurredAtUtc)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public string Serialize() => JsonSerializer.Serialize(this, Json);

    public static PaymentStateChangedEvent? Deserialize(string payload) =>
        JsonSerializer.Deserialize<PaymentStateChangedEvent>(payload, Json);
}
