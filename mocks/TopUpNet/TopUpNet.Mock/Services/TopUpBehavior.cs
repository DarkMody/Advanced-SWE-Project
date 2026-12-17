using TopUpNet.Mock.Dtos;
using TopUpNet.Mock.Models;
using Microsoft.AspNetCore.Mvc;

namespace TopUpNet.Mock.Services;

public sealed class TopUpBehavior(TopUpSettingsHolder settings)
{
    public async Task<IActionResult> ExecuteAsync(bool isAccept, Func<IActionResult> action, CancellationToken ct)
    {
        var s = settings.Current;
        if (s.Mode == MockMode.Down)
            return new ObjectResult(new ErrorResponse(ErrorCodes.ServiceUnavailable, "TopUpNet is unavailable (mock mode DOWN).")) { StatusCode = StatusCodes.Status503ServiceUnavailable };
        if (s.AcceptDelayMs > 0) await Task.Delay(s.AcceptDelayMs, ct);
        if (s.Mode == MockMode.Fail)
        {
            if (isAccept)
                return new OkObjectResult(new TopUpResponse(TopUpStatuses.Rejected, null, null, null, null, s.ErrorCode, "TopUpNet rejected the request (mock mode FAIL)."));
            return new ObjectResult(new ErrorResponse(s.ErrorCode, "TopUpNet rejected the request (mock mode FAIL).")) { StatusCode = StatusCodes.Status422UnprocessableEntity };
        }
        return action();
    }
}
