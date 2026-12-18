using System.Globalization;
using PayLink.Api.Persistence;

namespace PayLink.Api.Modules.Notifications;

public sealed record RetrySettings(int MaxRetries, IReadOnlyList<int> DelaysSeconds);

/// <summary>
/// Retry rules from SystemConfigurations (NotificationMaxRetries = 3, NotificationRetryDelaysSeconds = 30,120,600),
/// read on every use so an admin can change them without redeploying (FR-24). Defaults apply if a key is missing.
/// </summary>
public sealed class NotificationSettings(IPayLinkStore store)
{
    public const string MaxRetriesKey = "NotificationMaxRetries";
    public const string DelaysKey = "NotificationRetryDelaysSeconds";

    private static readonly int[] DefaultDelays = [30, 120, 600];

    public async Task<RetrySettings> GetAsync(CancellationToken ct)
    {
        var maxRetries = 3;
        var delays = DefaultDelays;

        var max = await store.GetSystemConfigAsync(MaxRetriesKey, ct);
        if (max is not null && int.TryParse(max.ConfigValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedMax) && parsedMax >= 0)
            maxRetries = parsedMax;

        var list = await store.GetSystemConfigAsync(DelaysKey, ct);
        if (list is not null)
        {
            var parsed = list.ConfigValue
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0 ? n : -1)
                .ToArray();
            if (parsed.Length > 0 && parsed.All(n => n >= 0))
                delays = parsed;
        }

        return new RetrySettings(maxRetries, delays);
    }
}
