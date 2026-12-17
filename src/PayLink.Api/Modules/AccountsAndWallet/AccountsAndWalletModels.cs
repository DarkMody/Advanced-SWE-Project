namespace PayLink.Api.Modules.AccountsAndWallet;

public enum UserRole
{
    Customer,
    Agent,
    Admin,
    Support
}

public enum AccountStatus
{
    Active,
    Blocked
}

public enum VerificationLevel
{
    Basic,
    Verified
}

public enum LedgerEntryType
{
    TopUpCard,
    TopUpAgentCash,
    Hold,
    ReleaseHold,
    FinalCharge,
    FeeIncome,
    AgentCommission,
    Refund
}

public enum BlockType
{
    VelocityAuto,
    SupportManual
}

public sealed record User
{
    public Guid Id { get; init; }
    public UserRole Role { get; init; }
    public required string FullName { get; init; }
    public required string PhoneNumber { get; init; }
    public string? EmailAddress { get; init; }
    public required string PasswordHash { get; init; }
    public string? TerminalCode { get; init; }
    public bool IsActive { get; init; } = true;
    public DateTime CreatedAtUtc { get; init; }
}

public sealed record Account
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public AccountStatus Status { get; init; }
    public VerificationLevel VerificationLevel { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime UpdatedAtUtc { get; init; }
}

public sealed record Wallet
{
    public Guid Id { get; init; }
    public Guid AccountId { get; init; }
    public string Currency { get; init; } = "EGP";
    public DateTime CreatedAtUtc { get; init; }
}

public sealed record LedgerEntry
{
    public Guid Id { get; init; }
    public Guid WalletId { get; init; }
    public Guid? PaymentId { get; init; }
    public Guid? InitiatingAgentUserId { get; init; }
    public LedgerEntryType EntryType { get; init; }
    public decimal AvailableDelta { get; init; }
    public decimal HeldDelta { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public string? PaymentReference { get; init; }
}

public sealed record AccountBlock
{
    public Guid Id { get; init; }
    public Guid AccountId { get; init; }
    public BlockType BlockType { get; init; }
    public required string Reason { get; init; }
    public Guid? BlockedByUserId { get; init; }
    public DateTime BlockedAtUtc { get; init; }
    public DateTime? ExpiresAtUtc { get; init; }
    public DateTime? UnblockedAtUtc { get; init; }
    public Guid? UnblockedByUserId { get; init; }

    public bool IsEffective(DateTime nowUtc) =>
        UnblockedAtUtc is null && (ExpiresAtUtc is null || ExpiresAtUtc > nowUtc);
}

public sealed record WalletBalance(
    Guid WalletId,
    Guid AccountId,
    string Currency,
    decimal AvailableBalance,
    decimal HeldBalance);

public sealed record AccountProfileResponse(
    Guid AccountId,
    Guid UserId,
    string FullName,
    string MaskedPhoneNumber,
    UserRole Role,
    AccountStatus Status,
    VerificationLevel VerificationLevel,
    decimal MinPaymentAmount,
    decimal MaxPaymentAmount,
    decimal DailyLimitAmount,
    WalletBalance Wallet,
    DateTime CreatedAtUtc);

public sealed record RegisterCustomerRequest(
    string FullName,
    string PhoneNumber,
    string Password,
    string? EmailAddress = null);

public sealed record UpgradeVerificationRequest(
    string Reason);

public sealed record UpgradeVerificationResponse(
    Guid AccountId,
    VerificationLevel VerificationLevel,
    decimal DailyLimitAmount,
    bool AlreadyVerified,
    string Message);

public sealed record CardTopUpRequest(
    decimal Amount,
    string CardNumber,
    string? CardHolderName = null,
    bool SimulateDecline = false);

public sealed record AgentCashTopUpRequest(
    Guid AgentUserId,
    decimal Amount,
    string? ReceiptNote = null);

public sealed record TopUpResponse(
    Guid LedgerEntryId,
    Guid WalletId,
    decimal AmountCredited,
    WalletBalance UpdatedBalance,
    DateTime OccurredAtUtc);

public sealed record HoldFundsRequest(
    Guid AccountId,
    Guid PaymentId,
    string PaymentReference,
    decimal Amount);

public sealed record FinalizeHoldRequest(
    Guid CustomerAccountId,
    Guid? InitiatingAgentUserId,
    Guid PaymentId,
    string PaymentReference,
    decimal PrincipalAmount,
    decimal FeeAmount,
    decimal AgentCommissionAmount);

public sealed record ReleaseHoldRequest(
    Guid CustomerAccountId,
    Guid PaymentId,
    string PaymentReference,
    decimal TotalHeldAmount,
    string Reason);

public sealed record RefundPaymentRequest(
    Guid CustomerAccountId,
    Guid PaymentId,
    string PaymentReference,
    decimal Amount,
    string Reason);
