using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Modules.Audit;
using PayLink.Api.Modules.BillerCatalog;
using PayLink.Api.Modules.Support;
using PayLink.Api.Shared;

namespace PayLink.Api.Persistence;

/// <summary>
/// Persistence abstraction implemented by both PostgreSQL (Npgsql with row locks)
/// and the thread-safe InMemory store used for fast CI/concurrency testing.
/// </summary>
public interface IPayLinkStore
{
    // Audit
    Task InsertAuditRecordAsync(AuditRecord record, CancellationToken ct = default);
    Task<PagedResult<AuditRecord>> SearchAuditRecordsAsync(AuditSearchFilter filter, CancellationToken ct = default);

    // Accounts & Wallet
    Task<User?> GetUserByIdAsync(Guid userId, CancellationToken ct = default);
    Task<User?> GetUserByPhoneAsync(string phoneNumber, CancellationToken ct = default);
    Task<(User User, Account Account, Wallet Wallet)?> GetAccountBundleAsync(Guid accountId, CancellationToken ct = default);
    Task<OperationResult<(User User, Account Account, Wallet Wallet)>> CreateCustomerAccountAsync(
        User user,
        Account account,
        Wallet wallet,
        AuditRecord auditRecord,
        CancellationToken ct = default);

    Task<OperationResult<Account>> UpgradeAccountVerificationAsync(
        Guid accountId,
        RequestActor actor,
        string reason,
        DateTime nowUtc,
        CancellationToken ct = default);

    Task<WalletBalance?> GetWalletBalanceAsync(Guid accountId, CancellationToken ct = default);
    Task<PagedResult<LedgerEntry>> GetLedgerHistoryAsync(Guid accountId, int page, int pageSize, CancellationToken ct = default);

    Task<OperationResult<TopUpResponse>> CreditTopUpAtomicAsync(
        Guid accountId,
        LedgerEntryType entryType,
        decimal amount,
        Guid? initiatingAgentUserId,
        string auditAction,
        string auditReason,
        object? auditNewValue,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default);

    Task<OperationResult<WalletBalance>> HoldFundsAtomicAsync(
        HoldFundsRequest request,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default);

    Task<OperationResult<WalletBalance>> FinalizeHoldAtomicAsync(
        FinalizeHoldRequest request,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default);

    Task<OperationResult<WalletBalance>> ReleaseHoldAtomicAsync(
        ReleaseHoldRequest request,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default);

    Task<OperationResult<WalletBalance>> RefundCompletedPaymentAtomicAsync(
        RefundPaymentRequest request,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default);

    // Biller Catalog & Config
    Task<IReadOnlyList<Biller>> GetBillersAsync(bool includeInactive, CancellationToken ct = default);
    Task<Biller?> GetBillerByIdAsync(Guid billerId, CancellationToken ct = default);
    Task<Biller?> GetBillerByCodeAsync(string code, CancellationToken ct = default);
    Task<OperationResult<Biller>> CreateBillerAsync(Biller biller, AuditRecord audit, CancellationToken ct = default);
    Task<OperationResult<Biller>> UpdateBillerAsync(Biller biller, AuditRecord audit, CancellationToken ct = default);

    Task<BillerServiceItem?> GetServiceByIdAsync(Guid serviceId, CancellationToken ct = default);
    Task<OperationResult<BillerServiceItem>> CreateServiceAsync(BillerServiceItem service, AuditRecord audit, CancellationToken ct = default);
    Task<OperationResult<BillerServiceItem>> UpdateServiceAsync(BillerServiceItem service, AuditRecord audit, CancellationToken ct = default);

    Task<IReadOnlyList<PaymentLimit>> GetPaymentLimitsAsync(CancellationToken ct = default);
    Task<PaymentLimit?> GetPaymentLimitByLevelAsync(string verificationLevel, CancellationToken ct = default);
    Task<OperationResult<PaymentLimit>> UpdatePaymentLimitAsync(
        string verificationLevel,
        decimal minAmount,
        decimal maxAmount,
        decimal dailyLimitAmount,
        int expectedVersion,
        AuditRecord audit,
        CancellationToken ct = default);

    Task<FeeRule?> GetActiveFeeRuleAsync(Guid serviceId, CancellationToken ct = default);
    Task<OperationResult<FeeRule>> UpdateFeeRuleAsync(
        Guid serviceId,
        UpdateFeeRuleRequest request,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default);

    Task<Promotion> CreatePromotionAsync(Promotion promotion, AuditRecord audit, CancellationToken ct = default);

    Task<SystemConfigurationItem?> GetSystemConfigAsync(string configKey, CancellationToken ct = default);
    Task<OperationResult<SystemConfigurationItem>> UpdateSystemConfigAsync(
        string configKey,
        string configValue,
        int expectedVersion,
        AuditRecord audit,
        DateTime nowUtc,
        CancellationToken ct = default);

    // Support & Payments Read/Block
    Task<PaymentSearchResponse?> SearchPaymentByReferenceAsync(string reference, CancellationToken ct = default);
    Task<OperationResult<AccountBlockActionResponse>> BlockAccountAtomicAsync(
        Guid accountId,
        string reason,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default);

    Task<OperationResult<AccountBlockActionResponse>> UnblockAccountAtomicAsync(
        Guid accountId,
        string reason,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default);

    Task<IReadOnlyList<AccountBlock>> GetAccountBlocksAsync(Guid accountId, CancellationToken ct = default);

    Task<OperationResult<ApproveRefundResponse>> ApproveCompletedPaymentRefundAtomicAsync(
        string paymentReference,
        string reason,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default);

    Task<OperationResult<RefundRequestRecord>> CreateRefundRequestAtomicAsync(
        string paymentReference,
        string reason,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default);

    Task<IReadOnlyList<RefundRequestRecord>> GetRefundRequestsAsync(
        RefundRequestStatus? status,
        CancellationToken ct = default);

    Task<DailyTotalsReport> GetDailyTotalsAsync(
        DateOnly cairoDate,
        DateTime windowStartUtc,
        DateTime windowEndUtc,
        CancellationToken ct = default);
}
