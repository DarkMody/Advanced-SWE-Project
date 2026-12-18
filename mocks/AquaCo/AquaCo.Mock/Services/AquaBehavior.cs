using AquaCo.Mock.Models;
using Microsoft.AspNetCore.Mvc;

namespace AquaCo.Mock.Services;

/// <summary>
/// Applies the configured mode and delay around a SOAP operation. The controller passes in how a
/// failure or an outage must look on the wire (SOAP), so this class stays protocol-free and testable.
/// </summary>
public sealed class AquaBehavior(AquaSettingsHolder settings)
{
    public async Task<IActionResult> ExecuteAsync(
        bool isPayment,
        Func<IActionResult> action,
        Func<AquaSettings, IActionResult> failResult,
        Func<IActionResult> downResult,
        CancellationToken ct)
    {
        var s = settings.Current;

        if (s.Mode == MockMode.Down)
            return downResult();

        var delayMs = s.PickDelayMs();

        if (s.Mode == MockMode.Fail)
        {
            await DelayAsync(delayMs, ct);
            return failResult(s);
        }

        if (isPayment && s.RecordPaymentOnTimeout)
        {
            // The biller "receives" the payment first, then is slow to answer.
            var result = action();
            await DelayAsync(delayMs, ct);
            return result;
        }

        // Slow first: if the caller gives up during the delay, nothing is recorded.
        await DelayAsync(delayMs, ct);
        return action();
    }

    private static Task DelayAsync(int delayMs, CancellationToken ct) =>
        delayMs > 0 ? Task.Delay(delayMs, ct) : Task.CompletedTask;
}
