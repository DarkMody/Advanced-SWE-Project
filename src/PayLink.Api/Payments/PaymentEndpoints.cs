using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Gateway;
using PayLink.Api.Endpoints;
using PayLink.Api.Modules.BillerCatalog;
using PayLink.Api.Modules.FeesAndCommissions;
using PayLink.Api.Persistence;

namespace PayLink.Api.Payments;

public sealed record InquiryRequest(Guid ServiceId, Dictionary<string, string> Fields);

/// <summary>
/// Amount is optional: when it is left out, the amount due is asked from the biller (inquiry) and charged in full.
/// The wallet that pays is the customer's, or the agent's own wallet when AgentAccountId is sent.
/// </summary>
public sealed record PayRequest(
    Guid CustomerAccountId, Guid ServiceId, decimal? Amount, Dictionary<string, string> Fields, Guid? AgentAccountId = null);

public sealed record PaymentResponse(
    string PaymentReference, PaymentState State, decimal Amount, decimal Fee, decimal Total, string Message);

public static class PaymentEndpoints
{
    public static void MapPaymentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/payments").WithTags("Payments");

        group.MapPost("/inquiry", async (InquiryRequest request, IPaymentRecordStore store, IBillerGateway billers, IFeeService fees, CancellationToken ct) =>
        {
            var (service, biller, error) = await FindServiceAsync(store, request.ServiceId, request.Fields, ct);
            if (error is not null)
                return Fail(400, "InvalidRequest", error);

            BillInquiryResult bill;
            try
            {
                bill = await billers.InquireAsync(new BillInquiryRequest(biller!.Code, request.Fields), ct);
            }
            catch (Exception exception) when (exception is UnknownBillerException or BillerConfigurationException)
            {
                return Fail(503, "BillerUnavailable", "This biller is not available right now.");
            }

            if (bill.Status != InquiryStatus.Found || bill.AmountDue is not { } due)
                return Fail(bill.Status == InquiryStatus.Unavailable ? 503 : 422, "Bill" + bill.Status, bill.Message ?? "No bill available.");

            var fee = (await fees.QuoteAsync(service!, due, paidByAgent: false, ct)).Fee;
            return Results.Ok(new { amountDue = due, fee, total = due + fee, customerName = bill.CustomerName });
        });

        group.MapPost("/", async (PayRequest request, HttpContext ctx, IPaymentRecordStore store, PaymentProcessingService payments, IFeeService fees, IBillerAdapterFactory adapters, IBillerGateway billers) =>
        {
            var ct = ctx.RequestAborted;
            var key = ctx.Request.Headers["Idempotency-Key"].FirstOrDefault()?.Trim();
            if (string.IsNullOrEmpty(key) || key.Length > 100)
                return Fail(400, "IdempotencyKeyRequired", "Send an Idempotency-Key header of 1 to 100 characters.");
            if (request.Amount is { } given && (given <= 0 || decimal.Round(given, 2) != given))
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
            // No adapter for this biller (e.g. NETCO is in the catalog but not integrated yet): say so now, before any money is held.
            try
            {
                adapters.Create(biller!.Code);
            }
            catch (UnknownBillerException)
            {
                return Fail(503, "BillerUnavailable", "This biller is not available right now.");
            }

            // No amount in the request: the amount due comes from the biller, so the caller never types it.
            var amount = request.Amount ?? 0m;
            if (request.Amount is null)
            {
                BillInquiryResult bill;
                try
                {
                    bill = await billers.InquireAsync(new BillInquiryRequest(biller.Code, request.Fields), ct);
                }
                catch (Exception exception) when (exception is UnknownBillerException or BillerConfigurationException)
                {
                    return Fail(503, "BillerUnavailable", "This biller is not available right now.");
                }

                if (bill.Status != InquiryStatus.Found || bill.AmountDue is not { } due)
                    return Fail(bill.Status == InquiryStatus.Unavailable ? 503 : 422, "Bill" + bill.Status, bill.Message ?? "No bill available.");
                amount = decimal.Round(due, 2);
            }

            if (amount < service!.MinAmount || amount > service.MaxAmount)
                return Fail(422, "AmountOutOfRange", $"Amount must be between {service.MinAmount:0.00} and {service.MaxAmount:0.00} EGP.");

            var quote = await fees.QuoteAsync(service, amount, paidByAgent: request.AgentAccountId is not null, ct);
            var fee = quote.Fee;
            var commission = quote.AgentCommission;

            var input = JsonSerializer.Serialize(new SortedDictionary<string, string>(request.Fields, StringComparer.Ordinal));
            // "0.##" so that 350 and 350.00 are the same request. "auto" = amount taken from the bill, so a retry with the same key is the same request.
            var amountKey = request.Amount is { } typed ? typed.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "auto";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
                $"{request.ServiceId}|{amountKey}|{request.AgentAccountId}|{input}"))));
            try
            {
                var payment = await payments.ProcessAsync(new PaymentCommand(request.CustomerAccountId, request.AgentAccountId,
                    service.Id, biller.Code, key, hash, input, amount, fee, commission), ct);
                return ToResult(payment);
            }
            catch (IdempotencyConflictException exception)
            {
                return Fail(409, "IdempotencyConflict", exception.Message);
            }
        });

        // Read one payment: its current state, amounts and history. Customer or agent who made it, Support and Admin.
        group.MapGet("/{reference}", async (string reference, HttpContext ctx, IPaymentRecordStore store) =>
        {
            var ct = ctx.RequestAborted;
            var actor = await EndpointHelpers.ResolveActorAsync(ctx, store);
            if (actor.UserId is not { } userId)
                return Fail(401, "Unauthorized", "A valid authenticated user is required.");

            var found = await store.SearchPaymentByReferenceAsync(reference.Trim(), ct);
            if (found is null)
                return Fail(404, "PaymentNotFound", "Payment not found.");

            var p = found.Payment;
            var isStaff = actor.Role is "Admin" or "Support";
            if (!isStaff)
            {
                var customer = await store.GetAccountBundleAsync(p.CustomerAccountId, ct);
                var agent = p.InitiatingAgentAccountId is { } agentAccountId
                    ? await store.GetAccountBundleAsync(agentAccountId, ct)
                    : null;
                var isParty = (customer is { } c && c.User.Id == userId) || (agent is { } a && a.User.Id == userId);
                if (!isParty)
                    return Fail(404, "PaymentNotFound", "Payment not found."); // same answer as "missing": do not reveal other people's references
            }

            return Results.Ok(new
            {
                paymentReference = p.PaymentReference,
                state = p.State,
                amount = p.PrincipalAmount,
                fee = p.FeeAmount,
                total = p.TotalAmount,
                biller = p.BillerName,
                service = p.ServiceName,
                customerIdentifier = p.CustomerIdentifierMasked,
                billerReference = p.BillerReference,
                failureReason = p.FailureReason,
                createdAtUtc = p.CreatedAtUtc,
                updatedAtUtc = p.UpdatedAtUtc,
                history = found.StateTransitions
            });
        })
        .WithSummary("Get a payment by its PayLink reference (owner, Support or Admin)");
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
}
