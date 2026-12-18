using Microsoft.AspNetCore.Mvc;
using TopUpNet.Mock.Dtos;

namespace TopUpNet.Mock.Controllers;

internal static class ApiErrors
{
    public static IActionResult Error(int statusCode, string errorCode, string message) =>
        new ObjectResult(new ErrorResponse(errorCode, message)) { StatusCode = statusCode };
}
