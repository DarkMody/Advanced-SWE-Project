using ElectroCo.Mock.Dtos;
using ElectroCo.Mock.Models;
using ElectroCo.Mock.Services;
using Microsoft.AspNetCore.Mvc;
namespace ElectroCo.Mock.Controllers;
[ApiController]
[Route("admin")]
public sealed class AdminController(MockSettingsHolder settings, MockStore store) : ControllerBase
{
    [HttpGet("config")] public IActionResult GetConfig() => Ok(MockConfigResponse.From(settings.Current));
    [HttpPost("config")] public IActionResult SetConfig([FromBody] MockConfigRequest request)
    {
        var current=settings.Current;
        if(request.DelayMs is <0 or >MockSettings.MaxDelayMs) return ApiErrors.Error(400,ErrorCodes.InvalidRequest,$"delayMs must be between 0 and {MockSettings.MaxDelayMs}.");
        if(request.ErrorCode is not null && string.IsNullOrWhiteSpace(request.ErrorCode)) return ApiErrors.Error(400,ErrorCodes.InvalidRequest,"errorCode must not be empty.");
        var updated=current with { Mode=request.Mode ?? current.Mode, DelayMs=request.DelayMs ?? current.DelayMs, ErrorCode=request.ErrorCode ?? current.ErrorCode, RecordPaymentOnTimeout=request.RecordPaymentOnTimeout ?? current.RecordPaymentOnTimeout };
        settings.Set(updated); return Ok(MockConfigResponse.From(updated));
    }
    [HttpPost("reset")] public IActionResult Reset() { store.Reset(); return NoContent(); }
}
