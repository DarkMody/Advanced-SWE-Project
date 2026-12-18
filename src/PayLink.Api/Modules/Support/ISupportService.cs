using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Shared;

namespace PayLink.Api.Modules.Support;

public interface ISupportService
{
    Task<OperationResult<PaymentSearchResponse>> SearchPaymentByReferenceAsync(
        string reference,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<AccountBlockActionResponse>> BlockAccountAsync(
        Guid accountId,
        AccountBlockActionRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<AccountBlockActionResponse>> UnblockAccountAsync(
        Guid accountId,
        AccountBlockActionRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<IReadOnlyList<AccountBlock>>> GetAccountBlocksAsync(
        Guid accountId,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<ApproveRefundResponse>> ApproveCompletedPaymentRefundAsync(
        string paymentReference,
        ApproveRefundRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<RefundRequestRecord>> RequestCustomerRefundAsync(
        string paymentReference,
        CustomerRefundRequestInput request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<IReadOnlyList<RefundRequestRecord>>> GetRefundRequestsAsync(
        RefundRequestStatus? status,
        RequestActor actor,
        CancellationToken ct = default);
}
