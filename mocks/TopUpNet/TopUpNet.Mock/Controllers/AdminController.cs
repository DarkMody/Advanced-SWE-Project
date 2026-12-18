using Microsoft.AspNetCore.Mvc;
using TopUpNet.Mock.Dtos;
using TopUpNet.Mock.Models;
using TopUpNet.Mock.Services;

namespace TopUpNet.Mock.Controllers;

[ApiController]
[Route("admin")]
public sealed class AdminController(TopUpSettingsHolder settings, TopUpStore store) : ControllerBase
{
    [HttpGet("config")]
    public IActionResult GetConfig() => Ok(MockConfigResponse.From(settings.Current));

    [HttpPost("config")]
    public IActionResult SetConfig([FromBody] MockConfigRequest request)
    {
        var current = settings.Current;
        if (request.AcceptDelayMs is < 0 or > TopUpSettings.MaxAcceptDelayMs)
            return ApiErrors.Error(400, ErrorCodes.InvalidRequest, $"acceptDelayMs must be between 0 and {TopUpSettings.MaxAcceptDelayMs}.");
        if (request.CallbackDelayMs is < 0 or > TopUpSettings.MaxCallbackDelayMs)
            return ApiErrors.Error(400, ErrorCodes.InvalidRequest, $"callbackDelayMs must be between 0 and {TopUpSettings.MaxCallbackDelayMs}.");
        if (request.ErrorCode is not null && string.IsNullOrWhiteSpace(request.ErrorCode))
            return ApiErrors.Error(400, ErrorCodes.InvalidRequest, "errorCode must not be empty.");
        if (request.FailureReason is not null && string.IsNullOrWhiteSpace(request.FailureReason))
            return ApiErrors.Error(400, ErrorCodes.InvalidRequest, "failureReason must not be empty.");

        var updated = current with
        {
            Mode = request.Mode ?? current.Mode,
            AcceptDelayMs = request.AcceptDelayMs ?? current.AcceptDelayMs,
            ErrorCode = request.ErrorCode ?? current.ErrorCode,
            CallbackEnabled = request.CallbackEnabled ?? current.CallbackEnabled,
            CallbackDelayMs = request.CallbackDelayMs ?? current.CallbackDelayMs,
            CallbackOutcome = request.CallbackOutcome ?? current.CallbackOutcome,
            FailureReason = request.FailureReason ?? current.FailureReason,
            DuplicateCallback = request.DuplicateCallback ?? current.DuplicateCallback
        };

        settings.Set(updated);
        return Ok(MockConfigResponse.From(updated));
    }

    [HttpPost("reset")]
    public IActionResult Reset()
    {
        store.Clear();
        return NoContent();
    }
}
