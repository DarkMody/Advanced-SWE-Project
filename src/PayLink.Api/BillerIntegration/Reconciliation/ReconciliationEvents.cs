using System.Text.Json;

namespace PayLink.Api.BillerIntegration.Reconciliation;

/// <summary>
/// How reconciliation runs. Same three modes as Notifications (ADR-004):
/// Embedded = runs inside this process (local runs, tests); Publisher = only puts a request on the broker (the API container);
/// Consumer = only reads requests from the broker and runs them (the reconciliation-worker container).
/// </summary>
public enum ReconciliationMode { Embedded, Publisher, Consumer }

public static class ReconciliationStreams
{
    public const string Requests = "paylink.reconciliation-requests";
    public const string Completed = "paylink.reconciliation-completed";
    public const string Group = "reconciliation";
}

internal static class ReconciliationEventJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static T? TryRead<T>(string payload) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(payload, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>"Please reconcile this day." Carries no payment data, only the day and who asked.</summary>
public sealed record ReconciliationRequestedEvent(Guid RequestId, DateOnly Date, string RequestedBy, DateTimeOffset RequestedAt)
{
    public string Serialize() => JsonSerializer.Serialize(this, ReconciliationEventJson.Options);

    public static ReconciliationRequestedEvent? Deserialize(string payload) =>
        ReconciliationEventJson.TryRead<ReconciliationRequestedEvent>(payload);
}

/// <summary>"This day was reconciled." A summary for whoever listens (dashboards, alerts); the report itself stays in the database.</summary>
public sealed record ReconciliationCompletedEvent(
    Guid RequestId, DateOnly Date, int Matched, int AutoResolved, int NeedsReview, DateTimeOffset CompletedAt)
{
    public string Serialize() => JsonSerializer.Serialize(this, ReconciliationEventJson.Options);

    public static ReconciliationCompletedEvent? Deserialize(string payload) =>
        ReconciliationEventJson.TryRead<ReconciliationCompletedEvent>(payload);
}
