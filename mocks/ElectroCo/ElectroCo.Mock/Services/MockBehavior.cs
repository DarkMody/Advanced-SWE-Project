using ElectroCo.Mock.Dtos;
using ElectroCo.Mock.Models;
using Microsoft.AspNetCore.Mvc;
namespace ElectroCo.Mock.Services;
public sealed class MockBehavior(MockSettingsHolder settings)
{
    public async Task<IActionResult> ExecuteAsync(bool isPayment,Func<IActionResult> action,CancellationToken ct)
    {
        var s=settings.Current;
        if(s.Mode==MockMode.Down) return new ObjectResult(new ErrorResponse(ErrorCodes.ServiceUnavailable,"ElectroCo is unavailable (mock mode DOWN).")){StatusCode=503};
        if(s.Mode==MockMode.Fail)
        {
            await DelayAsync(s.DelayMs,ct);
            if(isPayment) return new OkObjectResult(PaymentResponse.Refused(s.ErrorCode,"ElectroCo refused the request (mock mode FAIL)."));
            return new ObjectResult(new ErrorResponse(s.ErrorCode,"ElectroCo refused the request (mock mode FAIL).")){StatusCode=422};
        }
        if(isPayment && s.RecordPaymentOnTimeout) { var result=action(); await DelayAsync(s.DelayMs,ct); return result; }
        await DelayAsync(s.DelayMs,ct); return action();
    }
    private static Task DelayAsync(int delayMs,CancellationToken ct) => delayMs>0 ? Task.Delay(delayMs,ct) : Task.CompletedTask;
}
