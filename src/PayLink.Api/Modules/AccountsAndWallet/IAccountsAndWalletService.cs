using PayLink.Api.Modules.Audit;
using PayLink.Api.Shared;

namespace PayLink.Api.Modules.AccountsAndWallet;

/// <summary>
/// Public contract for the Accounts and Wallet module.
/// Balances are always computed from immutable LedgerEntries, never stored directly.
/// </summary>
public interface IAccountsAndWalletService
{
    Task<OperationResult<AccountProfileResponse>> RegisterCustomerAsync(
        RegisterCustomerRequest request,
        CancellationToken ct = default);

    Task<OperationResult<AccountProfileResponse>> GetProfileAsync(
        Guid accountId,
        CancellationToken ct = default);

    Task<OperationResult<UpgradeVerificationResponse>> UpgradeToVerifiedAsync(
        Guid accountId,
        UpgradeVerificationRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<WalletBalance>> GetWalletBalanceAsync(
        Guid accountId,
        CancellationToken ct = default);

    Task<OperationResult<PagedResult<LedgerEntry>>> GetTransactionHistoryAsync(
        Guid accountId,
        RequestActor actor,
        int page = 1,
        int pageSize = 20,
        CancellationToken ct = default);

    Task<OperationResult<TopUpResponse>> TopUpByCardAsync(
        Guid accountId,
        CardTopUpRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<TopUpResponse>> TopUpByAgentCashAsync(
        Guid customerAccountId,
        AgentCashTopUpRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<WalletBalance>> HoldFundsAsync(
        HoldFundsRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<WalletBalance>> FinalizeHoldAsync(
        FinalizeHoldRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<WalletBalance>> ReleaseHoldAsync(
        ReleaseHoldRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<WalletBalance>> RefundCompletedPaymentAsync(
        RefundPaymentRequest request,
        RequestActor actor,
        CancellationToken ct = default);
}
