using System.Globalization;

namespace AquaCo.Mock.Models;

public enum MockMode
{
    /// <summary>Normal behaviour.</summary>
    Normal,

    /// <summary>Every operation answers with the configured ResultCode (HTTP 200, SOAP style).</summary>
    Fail,

    /// <summary>Every SOAP call returns HTTP 503 with a SOAP Fault.</summary>
    Down
}

/// <summary>A water subscriber's bill. Amounts are in EGP (pounds).</summary>
public sealed record AquaBill(string SubscriberNo, string SubscriberName, decimal BillAmount, string BillNo);

public sealed record AquaPayment(
    string TransactionId,
    string ReceiptNo,
    string SubscriberNo,
    decimal Amount,
    DateTimeOffset PaidAt);

/// <summary>AquaCo's own error codes: deliberately different from ElectroCo's.</summary>
public static class ResultCodes
{
    public const string Ok = "0";
    public const string SubscriberNotFound = "1001";
    public const string InvalidRequest = "1002";
    public const string InvalidAmount = "1003";
    public const string TransactionNotFound = "1004";
    public const string AmountExceedsBill = "2001";
    public const string DuplicateTransaction = "2002";
    public const string ServiceError = "3001";
}

public sealed record AquaSettings(MockMode Mode, int MinDelayMs, int MaxDelayMs, string ErrorCode, bool RecordPaymentOnTimeout)
{
    public const int MaxDelayLimitMs = 60_000;

    /// <summary>AquaCo is slow: 2 to 4 seconds by default.</summary>
    public static AquaSettings Defaults { get; } = new(MockMode.Normal, 2000, 4000, ResultCodes.ServiceError, true);

    /// <summary>A random delay between Min and Max (equal values give a fixed delay).</summary>
    public int PickDelayMs() => MinDelayMs >= MaxDelayMs ? MinDelayMs : Random.Shared.Next(MinDelayMs, MaxDelayMs + 1);

    /// <summary>Reads AQUACO_MODE, AQUACO_MIN_DELAY_MS, AQUACO_MAX_DELAY_MS, AQUACO_ERROR_CODE, AQUACO_RECORD_ON_TIMEOUT.</summary>
    public static AquaSettings FromConfiguration(IConfiguration config)
    {
        var d = Defaults;

        var mode = Enum.TryParse<MockMode>(config["AQUACO_MODE"], ignoreCase: true, out var m) && Enum.IsDefined(m) ? m : d.Mode;

        var min = ParseDelay(config["AQUACO_MIN_DELAY_MS"], d.MinDelayMs);
        var max = ParseDelay(config["AQUACO_MAX_DELAY_MS"], d.MaxDelayMs);
        if (min > max) (min, max) = (d.MinDelayMs, d.MaxDelayMs);

        var code = config["AQUACO_ERROR_CODE"];
        if (string.IsNullOrWhiteSpace(code)) code = d.ErrorCode;

        var record = bool.TryParse(config["AQUACO_RECORD_ON_TIMEOUT"], out var r) ? r : d.RecordPaymentOnTimeout;

        return new AquaSettings(mode, min, max, code, record);
    }

    private static int ParseDelay(string? text, int fallback) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms) && ms is >= 0 and <= MaxDelayLimitMs
            ? ms
            : fallback;
}
