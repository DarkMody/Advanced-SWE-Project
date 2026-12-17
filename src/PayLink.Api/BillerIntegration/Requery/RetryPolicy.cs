using System.Globalization;

namespace PayLink.Api.BillerIntegration.Requery;

/// <summary>
/// When to ask a biller again about an Unknown payment: after 1, 5 and 15 minutes (each measured from the previous
/// attempt), then stop and wait for the nightly reconciliation. Configure with <c>Requery:DelaysMinutes</c>.
/// </summary>
public sealed class RetryPolicy
{
    private readonly IReadOnlyList<TimeSpan> _delays;

    public RetryPolicy(IReadOnlyList<TimeSpan> delays)
    {
        if (delays.Count == 0 || delays.Any(d => d <= TimeSpan.Zero))
            throw new ArgumentException("At least one delay is required, and every delay must be greater than zero.", nameof(delays));

        _delays = delays;
    }

    public static RetryPolicy Default { get; } = new([TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)]);

    /// <summary>How many times a payment is asked about before it waits for reconciliation.</summary>
    public int MaxAttempts => _delays.Count;

    /// <summary>For Payment Processing: store this in <c>payments.next_query_at</c> when a payment becomes Unknown.</summary>
    public DateTimeOffset FirstQueryAt(DateTimeOffset unknownSince) => unknownSince + _delays[0];

    /// <summary>When to ask again after <paramref name="attemptsDone"/> attempts, or null when the attempts are used up.</summary>
    public DateTimeOffset? NextQueryAt(int attemptsDone, DateTimeOffset now) =>
        attemptsDone < _delays.Count ? now + _delays[attemptsDone] : null;

    public static RetryPolicy FromConfiguration(IConfiguration requerySection)
    {
        var minutes = requerySection.GetSection("DelaysMinutes").GetChildren()
            .Select(c => double.Parse(c.Value ?? "", CultureInfo.InvariantCulture))
            .ToList();

        return minutes.Count == 0 ? Default : new RetryPolicy(minutes.Select(TimeSpan.FromMinutes).ToList());
    }
}

public sealed class RequeryOptions
{
    /// <summary>How often the background job looks for payments that are due.</summary>
    public int PollSeconds { get; set; } = 30;

    public int BatchSize { get; set; } = 50;
}
