using System.Globalization;

namespace TopUpNet.Mock.Models;

public enum MockMode
{
    /// <summary>Normal behaviour: top-ups are accepted and answered later by callback.</summary>
    Normal,

    /// <summary>TopUpNet rejects at once (accept call returns REJECTED, status query returns 422).</summary>
    Fail,

    /// <summary>Every /api/v1 call returns 503.</summary>
    Down
}

/// <summary>What the final callback will say.</summary>
public enum CallbackOutcome
{
    Success,
    Failed
}

public static class TopUpStatuses
{
    public const string Accepted = "ACCEPTED";
    public const string Success = "SUCCESS";
    public const string Failed = "FAILED";
    public const string Rejected = "REJECTED";
}

public static class ErrorCodes
{
    public const string InvalidRequest = "INVALID_REQUEST";
    public const string InvalidPhoneNumber = "INVALID_PHONE_NUMBER";
    public const string InvalidCallbackUrl = "INVALID_CALLBACK_URL";
    public const string InvalidAmount = "INVALID_AMOUNT";
    public const string ReferenceConflict = "REFERENCE_CONFLICT";
    public const string NotFound = "NOT_FOUND";
    public const string ServiceUnavailable = "SERVICE_UNAVAILABLE";
}

/// <summary>An accepted top-up. The outcome and the time it becomes final are decided when the request is accepted (from the settings at that moment); status is derived from the clock.</summary>
public sealed record TopUpRecord(
    string Reference,
    string TopUpNetReference,
    string PhoneNumber,
    decimal Amount,
    string CallbackUrl,
    DateTimeOffset AcceptedAt,
    DateTimeOffset CompleteAt,
    string FinalStatus,
    string? FailureReason)
{
    public string StatusAt(DateTimeOffset now) => now >= CompleteAt ? FinalStatus : TopUpStatuses.Accepted;
}

public sealed record TopUpSettings(
    MockMode Mode,
    int AcceptDelayMs,
    string ErrorCode,
    bool CallbackEnabled,
    int CallbackDelayMs,
    CallbackOutcome CallbackOutcome,
    string FailureReason,
    bool DuplicateCallback)
{
    public const int MaxAcceptDelayMs = 60_000;
    public const int MaxCallbackDelayMs = 3_600_000;

    public static TopUpSettings Defaults { get; } =
        new(MockMode.Normal, 100, "OPERATOR_UNAVAILABLE", true, 3000, CallbackOutcome.Success, "OPERATOR_REJECTED", false);

    public static TopUpSettings FromConfiguration(IConfiguration config)
    {
        var d = Defaults;
        var mode = Enum.TryParse<MockMode>(config["TOPUPNET_MODE"], ignoreCase: true, out var m) && Enum.IsDefined(m) ? m : d.Mode;
        var outcome = Enum.TryParse<CallbackOutcome>(config["TOPUPNET_CALLBACK_OUTCOME"], ignoreCase: true, out var o) && Enum.IsDefined(o) ? o : d.CallbackOutcome;
        var acceptDelay = ParseInt(config["TOPUPNET_ACCEPT_DELAY_MS"], MaxAcceptDelayMs, d.AcceptDelayMs);
        var callbackDelay = ParseInt(config["TOPUPNET_CALLBACK_DELAY_MS"], MaxCallbackDelayMs, d.CallbackDelayMs);
        var code = config["TOPUPNET_ERROR_CODE"];
        if (string.IsNullOrWhiteSpace(code)) code = d.ErrorCode;
        var reason = config["TOPUPNET_FAILURE_REASON"];
        if (string.IsNullOrWhiteSpace(reason)) reason = d.FailureReason;
        var enabled = bool.TryParse(config["TOPUPNET_CALLBACK_ENABLED"], out var e) ? e : d.CallbackEnabled;
        var duplicate = bool.TryParse(config["TOPUPNET_DUPLICATE_CALLBACK"], out var du) ? du : d.DuplicateCallback;
        return new TopUpSettings(mode, acceptDelay, code, enabled, callbackDelay, outcome, reason, duplicate);
    }

    private static int ParseInt(string? text, int max, int fallback) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v >= 0 && v <= max ? v : fallback;
}
