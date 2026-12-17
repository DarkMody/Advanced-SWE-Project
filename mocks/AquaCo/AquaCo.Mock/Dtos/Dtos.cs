using AquaCo.Mock.Models;

namespace AquaCo.Mock.Dtos;

// The SOAP traffic is raw XML (see Soap/SoapEnvelope.cs); these DTOs are only for the JSON admin API.

public sealed record ErrorResponse(string ErrorCode, string Message);

/// <summary>Only the fields that are present are changed.</summary>
public sealed record MockConfigRequest(MockMode? Mode, int? MinDelayMs, int? MaxDelayMs, string? ErrorCode, bool? RecordPaymentOnTimeout);

public sealed record MockConfigResponse(MockMode Mode, int MinDelayMs, int MaxDelayMs, string ErrorCode, bool RecordPaymentOnTimeout)
{
    public static MockConfigResponse From(AquaSettings s) =>
        new(s.Mode, s.MinDelayMs, s.MaxDelayMs, s.ErrorCode, s.RecordPaymentOnTimeout);
}
