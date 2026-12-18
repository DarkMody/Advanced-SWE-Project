using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using PayLink.Api.Modules.Audit;
using PayLink.Api.Persistence;
using PayLink.Api.Shared;

namespace PayLink.Api.Modules.AccountsAndWallet;

public sealed class AccountsAndWalletService(IPayLinkStore store, IAuditService auditService) : IAccountsAndWalletService
{
    public async Task<OperationResult<AccountProfileResponse>> RegisterCustomerAsync(
        RegisterCustomerRequest request,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.FullName))
        {
            return OperationResult<AccountProfileResponse>.Fail("ValidationError", "FullName is required.", 400);
        }
        if (string.IsNullOrWhiteSpace(request.PhoneNumber) || request.PhoneNumber.Trim().Length < 8)
        {
            return OperationResult<AccountProfileResponse>.Fail("ValidationError", "A valid PhoneNumber is required.", 400);
        }
        if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length < 6)
        {
            return OperationResult<AccountProfileResponse>.Fail("ValidationError", "Password must be at least 6 characters.", 400);
        }

        var normalizedPhone = request.PhoneNumber.Trim();
        var normalizedEmail = string.IsNullOrWhiteSpace(request.EmailAddress) ? null : request.EmailAddress.Trim().ToLowerInvariant();
        if (normalizedEmail is not null && !IsValidEmail(normalizedEmail))
        {
            return OperationResult<AccountProfileResponse>.Fail("ValidationError", "EmailAddress must be a valid email address.", 400);
        }
        var now = DateTime.UtcNow;
        var user = new User
        {
            Id = Guid.NewGuid(),
            Role = UserRole.Customer,
            FullName = request.FullName.Trim(),
            PhoneNumber = normalizedPhone,
            EmailAddress = normalizedEmail,
            PasswordHash = HashPassword(request.Password),
            IsActive = true,
            CreatedAtUtc = now
        };
        var account = new Account
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Status = AccountStatus.Active,
            VerificationLevel = VerificationLevel.Basic,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        var wallet = new Wallet
        {
            Id = Guid.NewGuid(),
            AccountId = account.Id,
            Currency = "EGP",
            CreatedAtUtc = now
        };
        var audit = new AuditRecord
        {
            Id = Guid.NewGuid(),
            ActorUserId = user.Id,
            ActorType = "Customer",
            Action = "CustomerRegistered",
            EntityType = "Account",
            EntityId = account.Id.ToString(),
            NewValueJson = $"{{\"VerificationLevel\":\"Basic\",\"MaskedPhone\":\"{MaskingHelper.MaskIdentifier(normalizedPhone)}\"}}",
            Reason = "New customer registration",
            OccurredAtUtc = now
        };

        var created = await store.CreateCustomerAccountAsync(user, account, wallet, audit, ct);
        if (!created.IsSuccess)
        {
            return OperationResult<AccountProfileResponse>.Fail(created.ErrorCode!, created.ErrorMessage!, created.HttpStatus);
        }

        var limits = await store.GetPaymentLimitByLevelAsync(VerificationLevel.Basic.ToString(), ct);
        var balance = new WalletBalance(wallet.Id, account.Id, wallet.Currency, 0.00m, 0.00m);

        return OperationResult<AccountProfileResponse>.Ok(new AccountProfileResponse(
            account.Id,
            user.Id,
            user.FullName,
            MaskingHelper.MaskIdentifier(user.PhoneNumber),
            user.Role,
            account.Status,
            account.VerificationLevel,
            limits?.MinPaymentAmount ?? 5.00m,
            limits?.MaxPaymentAmount ?? 10000.00m,
            limits?.DailyLimitAmount ?? 5000.00m,
            balance,
            account.CreatedAtUtc), 201);
    }

    public async Task<OperationResult<AccountProfileResponse>> GetProfileAsync(Guid accountId, CancellationToken ct = default)
    {
        var bundle = await store.GetAccountBundleAsync(accountId, ct);
        if (bundle is null)
        {
            return OperationResult<AccountProfileResponse>.Fail("AccountNotFound", "Account not found.", 404);
        }

        var (user, account, _) = bundle.Value;
        var limits = await store.GetPaymentLimitByLevelAsync(account.VerificationLevel.ToString(), ct);
        var balance = await store.GetWalletBalanceAsync(accountId, ct);

        return OperationResult<AccountProfileResponse>.Ok(new AccountProfileResponse(
            account.Id,
            user.Id,
            user.FullName,
            MaskingHelper.MaskIdentifier(user.PhoneNumber),
            user.Role,
            account.Status,
            account.VerificationLevel,
            limits?.MinPaymentAmount ?? 5.00m,
            limits?.MaxPaymentAmount ?? 10000.00m,
            limits?.DailyLimitAmount ?? 5000.00m,
            balance!,
            account.CreatedAtUtc));
    }

    public async Task<OperationResult<UpgradeVerificationResponse>> UpgradeToVerifiedAsync(
        Guid accountId,
        UpgradeVerificationRequest request,
        RequestActor actor,
        CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(
            actor, auditService, "UpgradeVerification", "Account", accountId.ToString(), ct, "Admin", "Support");
        if (!auth.IsSuccess)
        {
            return OperationResult<UpgradeVerificationResponse>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return OperationResult<UpgradeVerificationResponse>.Fail("ValidationError", "Reason is required.", 400);
        }

        var beforeBundle = await store.GetAccountBundleAsync(accountId, ct);
        if (beforeBundle is null)
        {
            return OperationResult<UpgradeVerificationResponse>.Fail("AccountNotFound", "Account not found.", 404);
        }

        var wasAlreadyVerified = beforeBundle.Value.Account.VerificationLevel == VerificationLevel.Verified;
        var upgraded = await store.UpgradeAccountVerificationAsync(accountId, actor, request.Reason.Trim(), DateTime.UtcNow, ct);
        if (!upgraded.IsSuccess)
        {
            return OperationResult<UpgradeVerificationResponse>.Fail(upgraded.ErrorCode!, upgraded.ErrorMessage!, upgraded.HttpStatus);
        }

        var verifiedLimit = await store.GetPaymentLimitByLevelAsync(VerificationLevel.Verified.ToString(), ct);
        return OperationResult<UpgradeVerificationResponse>.Ok(new UpgradeVerificationResponse(
            accountId,
            upgraded.Value!.VerificationLevel,
            verifiedLimit?.DailyLimitAmount ?? 30000.00m,
            wasAlreadyVerified,
            wasAlreadyVerified ? "Account is already verified; no changes applied." : "Account upgraded to Verified."));
    }

    public async Task<OperationResult<WalletBalance>> GetWalletBalanceAsync(Guid accountId, CancellationToken ct = default)
    {
        var balance = await store.GetWalletBalanceAsync(accountId, ct);
        return balance is null
            ? OperationResult<WalletBalance>.Fail("AccountNotFound", "Account or wallet not found.", 404)
            : OperationResult<WalletBalance>.Ok(balance);
    }

    public async Task<OperationResult<PagedResult<LedgerEntry>>> GetTransactionHistoryAsync(
        Guid accountId,
        RequestActor actor,
        int page = 1,
        int pageSize = 20,
        CancellationToken ct = default)
    {
        var bundle = await store.GetAccountBundleAsync(accountId, ct);
        if (bundle is null)
        {
            return OperationResult<PagedResult<LedgerEntry>>.Fail("AccountNotFound", "Account not found.", 404);
        }

        var isStaff = string.Equals(actor.Role, "Admin", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(actor.Role, "Support", StringComparison.OrdinalIgnoreCase);
        if (!isStaff && (!actor.UserId.HasValue || actor.UserId.Value != bundle.Value.Account.UserId))
        {
            await auditService.RecordAsync(
                actor,
                "AccessDenied",
                "Wallet",
                accountId.ToString(),
                "Attempted to read another user's transaction history.",
                ct: ct);
            return OperationResult<PagedResult<LedgerEntry>>.Fail("Forbidden", "You can only view your own transaction history.", 403);
        }

        var history = await store.GetLedgerHistoryAsync(accountId, page, pageSize, ct);
        return OperationResult<PagedResult<LedgerEntry>>.Ok(history);
    }

    public async Task<OperationResult<TopUpResponse>> TopUpByCardAsync(
        Guid accountId,
        CardTopUpRequest request,
        RequestActor actor,
        CancellationToken ct = default)
    {
        if (request.Amount <= 0 || AuthorizationHelper.HasMoreThanTwoDecimalPlaces(request.Amount))
        {
            return OperationResult<TopUpResponse>.Fail("InvalidAmount", "Top-up amount must be positive with at most 2 decimal places.", 400);
        }

        var digits = new string((request.CardNumber ?? string.Empty).Where(char.IsDigit).ToArray());
        if (digits.Length < 12 || digits.EndsWith("0000", StringComparison.Ordinal) || request.SimulateDecline)
        {
            var reason = digits.Length < 12
                ? "Invalid card number format."
                : "Simulated card payment was declined by the card issuer.";
            await auditService.RecordAsync(
                actor,
                "TopUpCardDeclined",
                "Account",
                accountId.ToString(),
                reason,
                newValue: new { request.Amount, CardLast4 = digits.Length >= 4 ? digits[^4..] : "****" },
                ct: ct);
            return OperationResult<TopUpResponse>.Fail("CardDeclined", reason, 422);
        }

        var last4 = digits[^4..];
        return await store.CreditTopUpAtomicAsync(
            accountId,
            LedgerEntryType.TopUpCard,
            request.Amount,
            null,
            "TopUpByCard",
            $"Simulated card top-up (****{last4})",
            new { Amount = request.Amount, CardLast4 = last4 },
            actor,
            DateTime.UtcNow,
            ct);
    }

    public async Task<OperationResult<TopUpResponse>> TopUpByAgentCashAsync(
        Guid customerAccountId,
        AgentCashTopUpRequest request,
        RequestActor actor,
        CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(
            actor, auditService, "AgentCashTopUp", "Account", customerAccountId.ToString(), ct, "Agent", "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<TopUpResponse>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }

        if (request.Amount <= 0 || AuthorizationHelper.HasMoreThanTwoDecimalPlaces(request.Amount))
        {
            return OperationResult<TopUpResponse>.Fail("InvalidAmount", "Top-up amount must be positive with at most 2 decimal places.", 400);
        }

        var agentUser = await store.GetUserByIdAsync(request.AgentUserId, ct);
        if (agentUser is null || agentUser.Role != UserRole.Agent || !agentUser.IsActive)
        {
            return OperationResult<TopUpResponse>.Fail("InvalidAgent", "Active agent user not found.", 404);
        }

        return await store.CreditTopUpAtomicAsync(
            customerAccountId,
            LedgerEntryType.TopUpAgentCash,
            request.Amount,
            request.AgentUserId,
            "TopUpByAgentCash",
            string.IsNullOrWhiteSpace(request.ReceiptNote)
                ? $"Agent cash top-up via terminal {agentUser.TerminalCode ?? agentUser.Id.ToString()}"
                : request.ReceiptNote.Trim(),
            new { Amount = request.Amount, AgentUserId = request.AgentUserId, agentUser.TerminalCode },
            actor,
            DateTime.UtcNow,
            ct);
    }

    public Task<OperationResult<WalletBalance>> HoldFundsAsync(HoldFundsRequest request, RequestActor actor, CancellationToken ct = default)
    {
        if (request.Amount <= 0 || AuthorizationHelper.HasMoreThanTwoDecimalPlaces(request.Amount))
        {
            return Task.FromResult(OperationResult<WalletBalance>.Fail("InvalidAmount", "Hold amount must be positive with at most 2 decimal places.", 400));
        }
        return store.HoldFundsAtomicAsync(request, actor, DateTime.UtcNow, ct);
    }

    public Task<OperationResult<WalletBalance>> FinalizeHoldAsync(FinalizeHoldRequest request, RequestActor actor, CancellationToken ct = default)
    {
        if (request.PrincipalAmount < 0 || request.FeeAmount < 0 || request.AgentCommissionAmount < 0)
        {
            return Task.FromResult(OperationResult<WalletBalance>.Fail("InvalidAmount", "Amounts cannot be negative.", 400));
        }
        return store.FinalizeHoldAtomicAsync(request, actor, DateTime.UtcNow, ct);
    }

    public Task<OperationResult<WalletBalance>> ReleaseHoldAsync(ReleaseHoldRequest request, RequestActor actor, CancellationToken ct = default)
    {
        if (request.TotalHeldAmount <= 0)
        {
            return Task.FromResult(OperationResult<WalletBalance>.Fail("InvalidAmount", "Release amount must be positive.", 400));
        }
        return store.ReleaseHoldAtomicAsync(request, actor, DateTime.UtcNow, ct);
    }

    public Task<OperationResult<WalletBalance>> RefundCompletedPaymentAsync(RefundPaymentRequest request, RequestActor actor, CancellationToken ct = default)
    {
        if (request.Amount <= 0)
        {
            return Task.FromResult(OperationResult<WalletBalance>.Fail("InvalidAmount", "Refund amount must be positive.", 400));
        }
        return store.RefundCompletedPaymentAtomicAsync(request, actor, DateTime.UtcNow, ct);
    }

    private static bool IsValidEmail(string email)
    {
        if (email.Length > 254 || email.Any(char.IsWhiteSpace))
            return false;
        try
        {
            var parsed = new MailAddress(email);
            return string.Equals(parsed.Address, email, StringComparison.OrdinalIgnoreCase);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, 10_000, HashAlgorithmName.SHA256, 32);
        return $"{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }
}
