using ElectroCo.Mock.Dtos;
using Microsoft.AspNetCore.Mvc;
namespace ElectroCo.Mock.Controllers;
internal static class ApiErrors
{
    public static IActionResult Error(int statusCode,string errorCode,string message) => new ObjectResult(new ErrorResponse(errorCode,message)) { StatusCode=statusCode };
}
