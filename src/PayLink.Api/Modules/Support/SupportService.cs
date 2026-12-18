using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Modules.Audit;
using PayLink.Api.Persistence;
using PayLink.Api.Shared;

namespace PayLink.Api.Modules.Support;

public sealed class SupportService(IPayLinkStore store, IAuditService auditService) : ISupportService
{
    public async Task<OperationResult<PaymentSearchResponse>> SearchPaymentByReferenceAsync(
        string reference,
        RequestActor actor,
        CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "SearchPayment", "Payment", reference ?? string.Empty, ct, "Support", "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<PaymentSearchResponse>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }
        if (string.IsNullOrWhiteSpace(reference))
        {
            return OperationResult<PaymentSearchResponse>.Fail("ValidationError", "Payment or biller reference is required.", 400);
        }

        var trimmed = reference.Trim();
        var result = await store.SearchPaymentByReferenceAsync(trimmed, ct);

        // US-43: Every support search is audited (read-only trace).
        await auditService.RecordAsync(
            actor,
            "SupportPaymentSearched",
            "Payment",
            trimmed,
            result is null ? $"Support searched reference '{trimmed}' (not found)." : $"Support inspected payment '{result.Payment.PaymentReference}'.",
            ct: ct);

        if (result is null)
        {
            return OperationResult<PaymentSearchResponse>.Fail("PaymentNotFound", $"No payment found for reference '{trimmed}'.", 404);
        }

        // Guarantee masking on support view even if raw data wasn't already masked
        var maskedResult = result with
        {
            Payment = result.Payment with
            {
                CustomerIdentifierMasked = MaskingHelper.MaskIdentifier(result.Payment.CustomerIdentifierMasked)
            }
        };

        return OperationResult<PaymentSearchResponse>.Ok(maskedResult);
    }

    public async Task<OperationResult<AccountBlockActionResponse>> BlockAccountAsync(
        Guid accountId,
        AccountBlockActionRequest request,
        RequestActor actor,
        CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "BlockAccount", "Account", accountId.ToString(), ct, "Support", "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<AccountBlockActionResponse>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return OperationResult<AccountBlockActionResponse>.Fail("ValidationError", "A reason is mandatory when blocking an account.", 400);
        }

        return await store.BlockAccountAtomicAsync(accountId, request.Reason.Trim(), actor, DateTime.UtcNow, ct);
    }

    public async Task<OperationResult<AccountBlockActionResponse>> UnblockAccountAsync(
        Guid accountId,
        AccountBlockActionRequest request,
        RequestActor actor,
        CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "UnblockAccount", "Account", accountId.ToString(), ct, "Support", "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<AccountBlockActionResponse>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return OperationResult<AccountBlockActionResponse>.Fail("ValidationError", "A reason is mandatory when unblocking an account.", 400);
        }

        return await store.UnblockAccountAtomicAsync(accountId, request.Reason.Trim(), actor, DateTime.UtcNow, ct);
    }

    public async Task<OperationResult<IReadOnlyList<AccountBlock>>> GetAccountBlocksAsync(
        Guid accountId,
        RequestActor actor,
        CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "ViewAccountBlocks", "Account", accountId.ToString(), ct, "Support", "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<IReadOnlyList<AccountBlock>>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }

        var blocks = await store.GetAccountBlocksAsync(accountId, ct);
        return OperationResult<IReadOnlyList<AccountBlock>>.Ok(blocks);
    }

    public async Task<OperationResult<ApproveRefundResponse>> ApproveCompletedPaymentRefundAsync(
        string paymentReference,
        ApproveRefundRequest request,
        RequestActor actor,
        CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "ApproveRefund", "Payment", paymentReference ?? string.Empty, ct, "Support", "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<ApproveRefundResponse>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }
        if (string.IsNullOrWhiteSpace(paymentReference) || string.IsNullOrWhiteSpace(request.Reason))
        {
            return OperationResult<ApproveRefundResponse>.Fail("ValidationError", "PaymentReference and Reason are required.", 400);
        }

        return await store.ApproveCompletedPaymentRefundAtomicAsync(paymentReference.Trim(), request.Reason.Trim(), actor, DateTime.UtcNow, ct);
    }

    public async Task<OperationResult<RefundRequestRecord>> RequestCustomerRefundAsync(
        string paymentReference,
        CustomerRefundRequestInput request,
        RequestActor actor,
        CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "RequestRefund", "Payment", paymentReference ?? string.Empty, ct, "Customer");
        if (!auth.IsSuccess)
        {
            return OperationResult<RefundRequestRecord>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }
        if (!actor.UserId.HasValue)
        {
            await auditService.RecordAsync(
                actor,
                "AccessDenied",
                "Payment",
                paymentReference ?? string.Empty,
                "Customer UserId is required to request a payment refund.",
                ct: ct);
            return OperationResult<RefundRequestRecord>.Fail("Forbidden", "Customer UserId header is required to request a refund.", 403);
        }
        if (string.IsNullOrWhiteSpace(paymentReference) || string.IsNullOrWhiteSpace(request.Reason))
        {
            return OperationResult<RefundRequestRecord>.Fail("ValidationError", "PaymentReference and Reason are required.", 400);
        }

        return await store.CreateRefundRequestAtomicAsync(paymentReference.Trim(), request.Reason.Trim(), actor, DateTime.UtcNow, ct);
    }

    public async Task<OperationResult<IReadOnlyList<RefundRequestRecord>>> GetRefundRequestsAsync(
        RefundRequestStatus? status,
        RequestActor actor,
        CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "ViewRefundRequests", "RefundRequest", status?.ToString() ?? "All", ct, "Support", "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<IReadOnlyList<RefundRequestRecord>>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }

        var items = await store.GetRefundRequestsAsync(status, ct);
        return OperationResult<IReadOnlyList<RefundRequestRecord>>.Ok(items);
    }
}
