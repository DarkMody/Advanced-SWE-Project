using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.Endpoints;
using PayLink.Api.Modules.BillerCatalog;
using PayLink.Api.Modules.FeesAndCommissions;
using PayLink.Api.Persistence;

namespace PayLink.Api.Payments;

public sealed record InquiryRequest(Guid ServiceId, Dictionary<string, string> Fields);

public sealed record PayRequest(
    Guid CustomerAccountId, Guid ServiceId, decimal Amount, Dictionary<string, string> Fields, Guid? AgentAccountId = null);

public sealed record PaymentResponse(
    string PaymentReference, PaymentState State, decimal Amount, decimal Fee, decimal Total, string Message);

public static class PaymentEndpoints
{
    public static void MapPaymentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/payments").WithTags("Payments");

        group.MapPost("/inquiry", async (InquiryRequest request, IPaymentRecordStore store, IBillerGateway billers, CancellationToken ct) =>
        {
            var (service, biller, error) = await FindServiceAsync(store, request.ServiceId, request.Fields, ct);
            if (error is not null)
                return Fail(400, "InvalidRequest", error);

            var bill = await billers.InquireAsync(new BillInquiryRequest(biller!.Code, request.Fields), ct);
            if (bill.Status != InquiryStatus.Found || bill.AmountDue is not { } due)
                return Fail(bill.Status == InquiryStatus.Unavailable ? 503 : 422, "Bill" + bill.Status, bill.Message ?? "No bill available.");

            var fee = await FeeAsync(store, service!, due, ct);
            return Results.Ok(new { amountDue = due, fee, total = due + fee, customerName = bill.CustomerName });
        });

        group.MapPost("/", async (PayRequest request, HttpContext ctx, IPaymentRecordStore store, PaymentProcessingService payments) =>
        {
            var ct = ctx.RequestAborted;
            var key = ctx.Request.Headers["Idempotency-Key"].FirstOrDefault()?.Trim();
            if (string.IsNullOrEmpty(key) || key.Length > 100)
                return Fail(400, "IdempotencyKeyRequired", "Send an Idempotency-Key header of 1 to 100 characters.");
            if (request.Amount <= 0 || decimal.Round(request.Amount, 2) != request.Amount)
                return Fail(400, "InvalidAmount", "Amount must be positive with at most two decimals.");

            var actor = await EndpointHelpers.ResolveActorAsync(ctx, store);
            var payer = await store.GetAccountBundleAsync(request.AgentAccountId ?? request.CustomerAccountId, ct);
            var requiredRole = request.AgentAccountId is null ? "Customer" : "Agent";
            if (payer is null || actor.UserId != payer.Value.User.Id || payer.Value.User.Role.ToString() != requiredRole)
                return Fail(403, "Forbidden", $"Only the {requiredRole.ToLowerInvariant()} who owns the account can pay.");
            if (await store.GetAccountBundleAsync(request.CustomerAccountId, ct) is null)
                return Fail(404, "AccountNotFound", "Customer account not found.");

            var (service, biller, error) = await FindServiceAsync(store, request.ServiceId, request.Fields, ct);
            if (error is not null)
                return Fail(400, "InvalidRequest", error);
            if (request.Amount < service!.MinAmount || request.Amount > service.MaxAmount)
                return Fail(422, "AmountOutOfRange", $"Amount must be between {service.MinAmount:0.00} and {service.MaxAmount:0.00} EGP.");

            var fee = await FeeAsync(store, service, request.Amount, ct);
            var rate = await store.GetSystemConfigAsync("AgentCommissionRate", ct);
            var commission = request.AgentAccountId is null
                ? 0
                : FeeCalculator.Round(fee * decimal.Parse(rate!.ConfigValue, System.Globalization.CultureInfo.InvariantCulture));

            var input = JsonSerializer.Serialize(new SortedDictionary<string, string>(request.Fields, StringComparer.Ordinal));
            // "0.##" so that 350 and 350.00 are the same request.
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
                $"{request.ServiceId}|{request.Amount:0.##}|{request.AgentAccountId}|{input}"))));
            try
            {
                var payment = await payments.ProcessAsync(new PaymentCommand(request.CustomerAccountId, request.AgentAccountId,
                    service.Id, biller!.Code, key, hash, input, request.Amount, fee, commission), ct);
                return ToResult(payment);
            }
            catch (IdempotencyConflictException exception)
            {
                return Fail(409, "IdempotencyConflict", exception.Message);
            }
        });
    }

    private static IResult ToResult(PaymentSnapshot p)
    {
        var (status, message) = p.State switch
        {
            PaymentState.Completed => (200, "Payment completed."),
            PaymentState.Rejected => (422, p.FailureReason ?? "Payment rejected."),
            PaymentState.Refunded or PaymentState.Failed => (200, "Payment failed; the money is back in the wallet."),
            _ => (202, "Payment is being processed.")
        };
        return Results.Json(new PaymentResponse(p.PaymentReference, p.State, p.PrincipalAmount, p.FeeAmount, p.TotalAmount, message),
            statusCode: status);
    }

    private static IResult Fail(int status, string code, string message) =>
        Results.Json(new ApiErrorResponse(code, message), statusCode: status);

    private static async Task<(BillerServiceItem? Service, Biller? Biller, string? Error)> FindServiceAsync(
        IPaymentRecordStore store, Guid serviceId, Dictionary<string, string>? fields, CancellationToken ct)
    {
        var service = await store.GetServiceByIdAsync(serviceId, ct);
        var biller = service is null ? null : await store.GetBillerByIdAsync(service.BillerId, ct);
        if (service is not { IsActive: true } || biller is not { IsActive: true })
            return (null, null, "Service is not available.");

        using var schema = JsonDocument.Parse(service.RequiredFieldsSchema);
        foreach (var field in schema.RootElement.EnumerateArray())
        {
            var name = field.GetProperty("name").GetString()!;
            var value = fields?.GetValueOrDefault(name);
            var pattern = field.TryGetProperty("pattern", out var p) ? p.GetString() : null;
            var required = field.TryGetProperty("required", out var r) && r.GetBoolean();
            if ((required && string.IsNullOrWhiteSpace(value))
                || (value is not null && pattern is not null && !Regex.IsMatch(value, pattern, RegexOptions.None, TimeSpan.FromSeconds(1))))
            {
                return (null, null, $"Field '{name}' is missing or invalid.");
            }
        }

        return (service, biller, null);
    }

    private static async Task<decimal> FeeAsync(IPaymentRecordStore store, BillerServiceItem service, decimal amount, CancellationToken ct)
    {
        var rule = await store.GetActiveFeeRuleAsync(service.Id, ct)
            ?? throw new InvalidOperationException($"No fee rule for service {service.Id}.");
        return FeeCalculator.Calculate(rule, amount, await store.HasActivePromotionAsync(service.BillerId, DateTime.UtcNow, ct));
    }
}
