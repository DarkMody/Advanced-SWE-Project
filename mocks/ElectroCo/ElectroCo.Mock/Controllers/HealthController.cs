using Microsoft.AspNetCore.Mvc;
namespace ElectroCo.Mock.Controllers;
[ApiController]
[Route("health")]
public sealed class HealthController : ControllerBase { [HttpGet] public IActionResult Get() => Ok(new { status="Healthy" }); }
