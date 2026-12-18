using PayLink.Api.Modules.AccountsAndWallet;

namespace PayLink.Api.Modules.Support;

public sealed record PaymentSummaryRecord
{
    public Guid Id { get; init; }
    public required string PaymentReference { get; init; }
    public string? BillerReference { get; init; }
    public Guid CustomerAccountId { get; init; }
    public Guid? InitiatingAgentAccountId { get; init; }
    public Guid ServiceId { get; init; }
    public required string BillerCode { get; init; }
    public required string BillerName { get; init; }
    public required string ServiceName { get; init; }
    public required string CustomerIdentifierMasked { get; init; }
    public decimal PrincipalAmount { get; init; }
    public decimal FeeAmount { get; init; }
    public decimal TotalAmount { get; init; }
    public decimal AgentCommissionAmount { get; init; }
    public required string State { get; init; }
    public string? FailureReason { get; init; }
    public bool IsReconciliationFlagged { get; init; }
    public string? ReconciliationNote { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime UpdatedAtUtc { get; init; }
}

public sealed record PaymentStateTransitionDto(
    Guid Id,
    string? FromState,
    string ToState,
    string Reason,
    DateTime TransitionedAtUtc);

public sealed record PaymentAttemptDto(
    Guid Id,
    int AttemptNumber,
    string AttemptType,
    string? RequestPayload,
    string? ResponsePayload,
    string Outcome,
    bool IsDuplicateCallback,
    DateTime AttemptedAtUtc);

public sealed record NotificationAttemptDto(
    int AttemptNumber,
    bool IsSuccess,
    bool IsPermanentError,
    string? ErrorMessage,
    DateTime AttemptedAtUtc);

public sealed record PaymentNotificationDto(
    Guid Id,
    string Channel,
    string EventType,
    string Status,
    int AttemptCount,
    DateTime CreatedAtUtc,
    IReadOnlyList<NotificationAttemptDto> Attempts);

public sealed record PaymentSearchResponse(
    PaymentSummaryRecord Payment,
    IReadOnlyList<PaymentStateTransitionDto> StateTransitions,
    IReadOnlyList<LedgerEntry> LedgerEntries,
    IReadOnlyList<PaymentAttemptDto> BillerAttempts,
    IReadOnlyList<PaymentNotificationDto> Notifications);

public sealed record AccountBlockActionRequest(string Reason);

public sealed record AccountBlockActionResponse(
    Guid AccountId,
    AccountStatus Status,
    Guid? BlockId,
    string Message,
    DateTime ActionAtUtc);

public sealed record ApproveRefundRequest(string Reason);

public sealed record ApproveRefundResponse(
    Guid PaymentId,
    string PaymentReference,
    decimal RefundedAmount,
    WalletBalance UpdatedBalance,
    DateTime RefundedAtUtc);

public enum RefundRequestStatus
{
    Pending,
    Approved,
    Rejected
}

public sealed record CustomerRefundRequestInput(string Reason);

public sealed record RefundRequestRecord
{
    public Guid Id { get; init; }
    public Guid PaymentId { get; init; }
    public required string PaymentReference { get; init; }
    public Guid CustomerAccountId { get; init; }
    public Guid? RequestedByUserId { get; init; }
    public required string Reason { get; init; }
    public RefundRequestStatus Status { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime? ResolvedAtUtc { get; init; }
    public Guid? ResolvedByUserId { get; init; }
    public string? ResolutionNote { get; init; }
}
