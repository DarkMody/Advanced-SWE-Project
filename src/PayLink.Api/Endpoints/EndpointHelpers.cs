using PayLink.Api.Persistence;
using PayLink.Api.Shared;

namespace PayLink.Api.Endpoints;

public static class EndpointHelpers
{
    public static async Task<RequestActor> ResolveActorAsync(HttpContext ctx, IPayLinkStore store)
    {
        Guid? userId = null;
        if (ctx.Request.Headers.TryGetValue("X-User-Id", out var idHeader) &&
            Guid.TryParse(idHeader.FirstOrDefault(), out var parsedId))
        {
            userId = parsedId;
        }

        string? role = null;
        if (ctx.Request.Headers.TryGetValue("X-User-Role", out var roleHeader))
        {
            role = roleHeader.FirstOrDefault()?.Trim();
        }

        if (userId.HasValue && string.IsNullOrWhiteSpace(role))
        {
            var user = await store.GetUserByIdAsync(userId.Value, ctx.RequestAborted);
            if (user is not null)
            {
                role = user.Role.ToString();
            }
        }

        var resolvedRole = string.IsNullOrWhiteSpace(role) ? "Anonymous" : role;
        var actorType = resolvedRole switch
        {
            var r when r.Equals("Admin", StringComparison.OrdinalIgnoreCase) => "Admin",
            var r when r.Equals("Support", StringComparison.OrdinalIgnoreCase) => "Support",
            var r when r.Equals("Agent", StringComparison.OrdinalIgnoreCase) => "Agent",
            var r when r.Equals("Customer", StringComparison.OrdinalIgnoreCase) => "Customer",
            var r when r.Equals("System", StringComparison.OrdinalIgnoreCase) => "System",
            _ => "Anonymous"
        };

        return new RequestActor(userId, resolvedRole, actorType);
    }

    public static IResult ToHttpResult<T>(OperationResult<T> result)
    {
        if (result.IsSuccess)
        {
            return result.HttpStatus == 201
                ? Results.Json(result.Value, statusCode: 201)
                : Results.Ok(result.Value);
        }

        return Results.Json(
            new ApiErrorResponse(result.ErrorCode ?? "Error", result.ErrorMessage ?? "Request failed."),
            statusCode: result.HttpStatus);
    }
}

public sealed record ApiErrorResponse(string ErrorCode, string ErrorMessage);
