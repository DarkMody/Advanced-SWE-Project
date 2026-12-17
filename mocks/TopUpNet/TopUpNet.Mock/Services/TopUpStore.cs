using System.Collections.Concurrent;
using TopUpNet.Mock.Models;

namespace TopUpNet.Mock.Services;

public sealed record AcceptResult(TopUpRecord Record, bool Created);

/// <summary>In-memory top-ups. Thread-safe.</summary>
public sealed class TopUpStore(TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, TopUpRecord> _records = new();

    /// <summary>
    /// Accepts a top-up. Idempotent on <paramref name="reference"/>: a repeated reference returns the first
    /// record (Created = false) and never creates a second one.
    /// </summary>
    public AcceptResult Accept(string reference, string phoneNumber, decimal amount, string callbackUrl, TopUpSettings settings)
    {
        var now = clock.GetUtcNow();
        var failed = settings.CallbackOutcome == CallbackOutcome.Failed;

        var candidate = new TopUpRecord(
            reference,
            "TN-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant(),
            phoneNumber,
            amount,
            callbackUrl,
            now,
            now.AddMilliseconds(settings.CallbackDelayMs),
            failed ? TopUpStatuses.Failed : TopUpStatuses.Success,
            failed ? settings.FailureReason : null);

        var stored = _records.GetOrAdd(reference, candidate);
        return new AcceptResult(stored, ReferenceEquals(stored, candidate));
    }

    public TopUpRecord? Find(string reference) =>
        _records.TryGetValue(reference, out var record) ? record : null;

    /// <summary>Successful top-ups that became final on <paramref name="date"/> (UTC): what the settlement file lists.</summary>
    public IReadOnlyList<TopUpRecord> GetSettledForDate(DateOnly date)
    {
        var now = clock.GetUtcNow();
        return _records.Values
            .Where(r => r.FinalStatus == TopUpStatuses.Success
                        && r.CompleteAt <= now
                        && DateOnly.FromDateTime(r.CompleteAt.UtcDateTime) == date)
            .OrderBy(r => r.CompleteAt)
            .ThenBy(r => r.Reference, StringComparer.Ordinal)
            .ToList();
    }

    public void Clear() => _records.Clear();
}
