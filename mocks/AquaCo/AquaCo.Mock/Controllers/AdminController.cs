using AquaCo.Mock.Dtos;
using AquaCo.Mock.Models;
using AquaCo.Mock.Services;
using Microsoft.AspNetCore.Mvc;

namespace AquaCo.Mock.Controllers;

/// <summary>Controls for tests and demos (JSON): change behaviour at runtime, wipe recorded payments.</summary>
[ApiController]
[Route("admin")]
public sealed class AdminController(AquaSettingsHolder settings, AquaService service) : ControllerBase
{
    [HttpGet("config")]
    public IActionResult GetConfig() => Ok(MockConfigResponse.From(settings.Current));

    [HttpPost("config")]
    public IActionResult SetConfig([FromBody] MockConfigRequest request)
    {
        var current = settings.Current;

        if (request.MinDelayMs is < 0 or > AquaSettings.MaxDelayLimitMs || request.MaxDelayMs is < 0 or > AquaSettings.MaxDelayLimitMs)
            return BadRequest(new ErrorResponse("INVALID_REQUEST", $"minDelayMs and maxDelayMs must be between 0 and {AquaSettings.MaxDelayLimitMs}."));

        if (request.ErrorCode is not null && string.IsNullOrWhiteSpace(request.ErrorCode))
            return BadRequest(new ErrorResponse("INVALID_REQUEST", "errorCode must not be empty."));

        var updated = current with
        {
            Mode = request.Mode ?? current.Mode,
            MinDelayMs = request.MinDelayMs ?? current.MinDelayMs,
            MaxDelayMs = request.MaxDelayMs ?? current.MaxDelayMs,
            ErrorCode = request.ErrorCode ?? current.ErrorCode,
            RecordPaymentOnTimeout = request.RecordPaymentOnTimeout ?? current.RecordPaymentOnTimeout
        };

        if (updated.MinDelayMs > updated.MaxDelayMs)
            return BadRequest(new ErrorResponse("INVALID_REQUEST", "minDelayMs must not be greater than maxDelayMs."));

        settings.Set(updated);
        return Ok(MockConfigResponse.From(updated));
    }

    [HttpPost("reset")]
    public IActionResult Reset()
    {
        service.Reset();
        return NoContent();
    }
}
