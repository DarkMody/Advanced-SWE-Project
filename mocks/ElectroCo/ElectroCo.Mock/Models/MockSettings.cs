using System.Globalization;

namespace ElectroCo.Mock.Models;

/// <summary>Immutable snapshot of the mock's behaviour settings.</summary>
/// <param name="Mode">Normal, Fail or Down.</param>
/// <param name="DelayMs">Delay before answering, in milliseconds.</param>
/// <param name="ErrorCode">Error code returned in Fail mode.</param>
/// <param name="RecordPaymentOnTimeout">true: record even if caller gives up while mock is delaying; false: slow first and record only after.</param>
public sealed record MockSettings(MockMode Mode, int DelayMs, string ErrorCode, bool RecordPaymentOnTimeout)
{
    public const int MaxDelayMs = 60_000;
    public static MockSettings Defaults { get; } = new(MockMode.Normal, 200, "BILLER_REJECTED", true);
    public static MockSettings FromConfiguration(IConfiguration config)
    {
        var d=Defaults;
        var mode=Enum.TryParse<MockMode>(config["ELECTROCO_MODE"],true,out var m) && Enum.IsDefined(m) ? m : d.Mode;
        var delay=int.TryParse(config["ELECTROCO_DELAY_MS"],NumberStyles.Integer,CultureInfo.InvariantCulture,out var ms) && ms is >=0 and <=MaxDelayMs ? ms : d.DelayMs;
        var code=config["ELECTROCO_ERROR_CODE"]; if(string.IsNullOrWhiteSpace(code)) code=d.ErrorCode;
        var record=bool.TryParse(config["ELECTROCO_RECORD_ON_TIMEOUT"],out var r) ? r : d.RecordPaymentOnTimeout;
        return new MockSettings(mode,delay,code,record);
    }
}
