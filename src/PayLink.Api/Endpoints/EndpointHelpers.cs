using System.Security.Claims;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using PayLink.Api.Persistence;
using PayLink.Api.Shared;
using PayLink.Api.Modules.Audit;

namespace PayLink.Api.Endpoints;

public static class EndpointHelpers
{
    /// <summary>
    /// Resolves the actor from a verified principal when authentication middleware is configured.
    /// For the course demo only, Development may use X-User-Id; the role is always loaded from the user store.
    /// X-User-Role is intentionally never trusted.
    /// </summary>
    public static async Task<RequestActor> ResolveActorAsync(HttpContext ctx, IPayLinkStore store)
    {
        Guid? userId = null;
        var principal = ctx.User;
        if (principal.Identity?.IsAuthenticated == true)
        {
            var claimValue = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value
                ?? principal.FindFirst("sub")?.Value
                ?? principal.FindFirst("user_id")?.Value;
            if (Guid.TryParse(claimValue, out var claimId))
                userId = claimId;
        }
        else if (ctx.RequestServices.GetService<IWebHostEnvironment>()?.IsDevelopment() == true &&
                 ctx.Request.Headers.TryGetValue("X-User-Id", out var idHeader) &&
                 Guid.TryParse(idHeader.FirstOrDefault(), out var demoId))
        {
            userId = demoId;
        }

        if (!userId.HasValue)
            return new RequestActor(null, "Anonymous", "Anonymous");

        var user = await store.GetUserByIdAsync(userId.Value, ctx.RequestAborted);
        if (user is null || !user.IsActive)
            return new RequestActor(null, "Anonymous", "Anonymous");

        var role = user.Role.ToString();
        var actorType = role switch
        {
            "Admin" => "Admin",
            "Support" => "Support",
            "Agent" => "Agent",
            "Customer" => "Customer",
            _ => "Anonymous"
        };

        return actorType == "Anonymous"
            ? new RequestActor(null, "Anonymous", "Anonymous")
            : new RequestActor(user.Id, role, actorType);
    }

    /// <summary>
    /// Protects account profile and wallet read models. Customers and agents may read only
    /// their own account; Support and Admin may read any account. Identity is resolved from
    /// verified claims (or the Development-only demo header), never from a caller role header.
    /// </summary>
    public static async Task<IResult?> EnsureAccountReadAccessAsync(
        HttpContext ctx,
        IPayLinkStore store,
        IAuditService auditService,
        Guid accountId)
    {
        var actor = await ResolveActorAsync(ctx, store);
        if (!actor.UserId.HasValue)
        {
            return Results.Json(
                new ApiErrorResponse("Unauthorized", "A valid authenticated user is required."),
                statusCode: StatusCodes.Status401Unauthorized);
        }

        var bundle = await store.GetAccountBundleAsync(accountId, ctx.RequestAborted);
        if (bundle is null)
        {
            return Results.Json(
                new ApiErrorResponse("AccountNotFound", "Account not found."),
                statusCode: StatusCodes.Status404NotFound);
        }

        var isStaff = string.Equals(actor.Role, "Admin", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(actor.Role, "Support", StringComparison.OrdinalIgnoreCase);
        var isOwner = actor.UserId.Value == bundle.Value.Account.UserId;
        if (!isStaff && !isOwner)
        {
            await auditService.RecordAsync(
                actor,
                "AccessDenied",
                "Account",
                accountId.ToString(),
                "Attempted to read another user's account profile or wallet.",
                ct: ctx.RequestAborted);
            return Results.Json(
                new ApiErrorResponse("Forbidden", "You can only view your own account and wallet."),
                statusCode: StatusCodes.Status403Forbidden);
        }

        return null;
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
