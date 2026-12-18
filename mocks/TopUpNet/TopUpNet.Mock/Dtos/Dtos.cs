using TopUpNet.Mock.Models;

namespace TopUpNet.Mock.Dtos;

public sealed record TopUpRequest(string? Reference, string? PhoneNumber, decimal? Amount, string? CallbackUrl);

public sealed record TopUpResponse(string Status, string? Reference, string? TopUpNetReference, string? Reason, DateTimeOffset? CompletedAt, string? ErrorCode, string? Message);

public sealed record CallbackPayload(string Reference, string TopUpNetReference, string Status, string? Reason, DateTimeOffset CompletedAt);

public sealed record ErrorResponse(string ErrorCode, string Message);

public sealed record MockConfigRequest(MockMode? Mode, int? AcceptDelayMs, string? ErrorCode, bool? CallbackEnabled, int? CallbackDelayMs, CallbackOutcome? CallbackOutcome, string? FailureReason, bool? DuplicateCallback);

public sealed record MockConfigResponse(MockMode Mode, int AcceptDelayMs, string ErrorCode, bool CallbackEnabled, int CallbackDelayMs, CallbackOutcome CallbackOutcome, string FailureReason, bool DuplicateCallback)
{
    public static MockConfigResponse From(TopUpSettings s) => new(s.Mode, s.AcceptDelayMs, s.ErrorCode, s.CallbackEnabled, s.CallbackDelayMs, s.CallbackOutcome, s.FailureReason, s.DuplicateCallback);
}
