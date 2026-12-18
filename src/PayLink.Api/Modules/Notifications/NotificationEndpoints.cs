using PayLink.Api.Endpoints;
using PayLink.Api.Modules.Notifications.Channels;
using PayLink.Api.Persistence;

namespace PayLink.Api.Modules.Notifications;

public sealed record SmsOutageRequest(bool Down);

public static class NotificationEndpoints
{
    public static void MapNotificationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin/notifications").WithTags("Notifications");

        group.MapGet("/sms-provider", async (HttpContext http, IPayLinkStore store, ProviderSwitch sms) =>
            await IsAdminAsync(http, store)
                ? Results.Ok(new { down = sms.IsDown })
                : Forbidden())
            .WithSummary("Is the (mock) SMS provider simulating an outage?");

        group.MapPost("/sms-provider", async (SmsOutageRequest request, HttpContext http, IPayLinkStore store, ProviderSwitch sms) =>
        {
            if (!await IsAdminAsync(http, store))
                return Forbidden();
            sms.IsDown = request.Down;
            return Results.Ok(new { down = sms.IsDown });
        })
        .WithSummary("Simulate an SMS provider outage (hard case 5). Applies to the process that sends notifications.");

        group.MapGet("/payments/{paymentId:guid}", async (Guid paymentId, HttpContext http, IPayLinkStore store, INotificationStore notifications, CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            if (actor.ActorType is not ("Admin" or "Support"))
                return Forbidden();

            var rows = await notifications.GetForPaymentAsync(paymentId, ct);
            var result = new List<object>();
            foreach (var row in rows)
            {
                var attempts = await notifications.GetAttemptsAsync(row.Id, ct);
                result.Add(new
                {
                    row.Id,
                    row.Channel,
                    row.EventType,
                    row.Status,
                    row.AttemptCount,
                    row.NextRetryAtUtc,
                    row.CreatedAtUtc,
                    attempts = attempts.Select(a => new { a.AttemptNumber, a.IsSuccess, a.IsPermanentError, a.ErrorMessage, a.AttemptedAtUtc })
                });
            }

            return Results.Ok(result);
        })
        .WithSummary("Notifications of a payment with every delivery attempt (Admin or Support)");
    }

    private static async Task<bool> IsAdminAsync(HttpContext http, IPayLinkStore store) =>
        (await EndpointHelpers.ResolveActorAsync(http, store)).ActorType == "Admin";

    private static IResult Forbidden() =>
        Results.Json(new ApiErrorResponse("Forbidden", "Only an administrator can do this."), statusCode: 403);
}
