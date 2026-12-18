using System.Collections.Concurrent;
using System.Text.Json;
using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Modules.Audit;
using PayLink.Api.Modules.BillerCatalog;
using PayLink.Api.Modules.Support;
using PayLink.Api.Shared;

namespace PayLink.Api.Persistence;

/// <summary>
/// Thread-safe in-memory data store mirroring the PostgreSQL schema and locking semantics.
/// Used when no PostgreSQL connection string is configured and for fast CI/concurrency unit tests.
/// </summary>
public sealed partial class InMemoryPayLinkStore : IPayLinkStore
{
    private readonly ConcurrentDictionary<Guid, User> _users = new();
    private readonly ConcurrentDictionary<Guid, Account> _accounts = new();
    private readonly ConcurrentDictionary<Guid, Wallet> _wallets = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _walletLocks = new();
    private readonly object _catalogLock = new();
    private readonly object _ledgerLock = new();

    private readonly List<LedgerEntry> _ledgerEntries = [];
    private readonly List<AuditRecord> _auditRecords = [];
    private readonly List<AccountBlock> _accountBlocks = [];
    private readonly Dictionary<Guid, Biller> _billers = [];
    private readonly Dictionary<Guid, BillerServiceItem> _services = [];
    private readonly List<FeeRule> _feeRules = [];
    private readonly List<Promotion> _promotions = [];
    private readonly Dictionary<string, PaymentLimit> _paymentLimits = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SystemConfigurationItem> _systemConfigs = new(StringComparer.OrdinalIgnoreCase);

    // Read-model collections for Support search & refund approval tests (populated by Payment/Notification modules or test fixtures)
    private readonly Dictionary<Guid, PaymentSummaryRecord> _payments = [];
    private readonly List<(Guid PaymentId, PaymentStateTransitionDto Transition)> _transitions = [];
    private readonly List<(Guid PaymentId, PaymentAttemptDto Attempt)> _paymentAttempts = [];
    private readonly List<(Guid PaymentId, PaymentNotificationDto Notification)> _notifications = [];
    private readonly List<RefundRequestRecord> _refundRequests = [];

    public InMemoryPayLinkStore()
    {
        SeedInitialData();
    }

    private void SeedInitialData()
    {
        var now = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

        _paymentLimits["Basic"] = new PaymentLimit
        {
            Id = Guid.Parse("11111111-1111-1111-1111-111111111101"),
            VerificationLevel = "Basic",
            MinPaymentAmount = 5.00m,
            MaxPaymentAmount = 10000.00m,
            DailyLimitAmount = 5000.00m,
            Version = 1
        };
        _paymentLimits["Verified"] = new PaymentLimit
        {
            Id = Guid.Parse("11111111-1111-1111-1111-111111111102"),
            VerificationLevel = "Verified",
            MinPaymentAmount = 5.00m,
            MaxPaymentAmount = 10000.00m,
            DailyLimitAmount = 30000.00m,
            Version = 1
        };

        var configs = new (string Key, string Val, string Desc)[]
        {
            ("AgentCommissionRate", "0.40", "Agent commission as fraction of service fee (40%)"),
            ("VelocityMaxAttempts", "5", "Max payment attempts per account in window before block"),
            ("VelocityWindowSeconds", "60", "Velocity rule sliding window in seconds"),
            ("VelocityBlockDurationMinutes", "10", "Automatic velocity block duration in minutes"),
            ("BillerTimeoutSeconds", "10", "Live biller request timeout in seconds"),
            ("UnknownRequeryDelaysMinutes", "1,5,15", "Re-query schedule in minutes for Unknown payments"),
            ("NotificationMaxRetries", "3", "Maximum retry attempts after initial notification failure"),
            ("NotificationRetryDelaysSeconds", "30,120,600", "Delay schedule in seconds for notification retries")
        };

        foreach (var (key, val, desc) in configs)
        {
            _systemConfigs[key] = new SystemConfigurationItem
            {
                ConfigKey = key,
                ConfigValue = val,
                Description = desc,
                Version = 1,
                UpdatedAtUtc = now
            };
        }

        var electroId = Guid.Parse("22222222-2222-2222-2222-222222222201");
        var aquaId = Guid.Parse("22222222-2222-2222-2222-222222222202");
        var topUpId = Guid.Parse("22222222-2222-2222-2222-222222222203");
        var netCoId = Guid.Parse("22222222-2222-2222-2222-222222222204");

        _billers[electroId] = new Biller { Id = electroId, Code = "ELECTROCO", Name = "ElectroCo Electricity", ProtocolType = "REST_JSON", IsActive = true, CreatedAtUtc = now };
        _billers[aquaId] = new Biller { Id = aquaId, Code = "AQUACO", Name = "AquaCo Water", ProtocolType = "SOAP_XML", IsActive = true, CreatedAtUtc = now };
        _billers[topUpId] = new Biller { Id = topUpId, Code = "TOPUPNET", Name = "TopUpNet Mobile", ProtocolType = "REST_ASYNC", IsActive = true, CreatedAtUtc = now };
        _billers[netCoId] = new Biller { Id = netCoId, Code = "NETCO", Name = "NetCo Internet", ProtocolType = "BATCH_CSV", IsActive = true, CreatedAtUtc = now };

        var s1 = Guid.Parse("33333333-3333-3333-3333-333333333301");
        var s2 = Guid.Parse("33333333-3333-3333-3333-333333333302");
        var s3 = Guid.Parse("33333333-3333-3333-3333-333333333303");
        var s4 = Guid.Parse("33333333-3333-3333-3333-333333333304");

        _services[s1] = new BillerServiceItem { Id = s1, BillerId = electroId, Name = "Electricity Bill Payment", ServiceType = "Electricity", RequiredFieldsSchema = "[{\"name\":\"meter_number\",\"label\":\"Meter Number\",\"type\":\"string\",\"pattern\":\"^[0-9]{6,14}$\",\"required\":true}]", MinAmount = 5.00m, MaxAmount = 10000.00m, IsActive = true };
        _services[s2] = new BillerServiceItem { Id = s2, BillerId = aquaId, Name = "Water Bill Payment", ServiceType = "Water", RequiredFieldsSchema = "[{\"name\":\"subscriber_number\",\"label\":\"Water Subscription Number\",\"type\":\"string\",\"pattern\":\"^[A-Za-z0-9]{6,16}$\",\"required\":true}]", MinAmount = 5.00m, MaxAmount = 10000.00m, IsActive = true };
        _services[s3] = new BillerServiceItem { Id = s3, BillerId = topUpId, Name = "Mobile Top-Up", ServiceType = "MobileTopUp", RequiredFieldsSchema = "[{\"name\":\"phone_number\",\"label\":\"Mobile Number\",\"type\":\"string\",\"pattern\":\"^01[0125][0-9]{8}$\",\"required\":true}]", MinAmount = 5.00m, MaxAmount = 10000.00m, IsActive = true };
        _services[s4] = new BillerServiceItem { Id = s4, BillerId = netCoId, Name = "Home Internet Bill", ServiceType = "Internet", RequiredFieldsSchema = "[{\"name\":\"landlineNumber\",\"label\":\"Landline Number\",\"type\":\"string\",\"pattern\":\"^0[0-9]{8,10}$\",\"required\":true}]", MinAmount = 5.00m, MaxAmount = 10000.00m, IsActive = true };

        _feeRules.Add(new FeeRule { Id = Guid.Parse("44444444-4444-4444-4444-444444444401"), ServiceId = s1, CalculationType = "Fixed", FixedAmount = 2.50m, Version = 1, EffectiveFromUtc = now, UpdatedAtUtc = now });
        _feeRules.Add(new FeeRule { Id = Guid.Parse("44444444-4444-4444-4444-444444444402"), ServiceId = s2, CalculationType = "Fixed", FixedAmount = 2.50m, Version = 1, EffectiveFromUtc = now, UpdatedAtUtc = now });
        _feeRules.Add(new FeeRule { Id = Guid.Parse("44444444-4444-4444-4444-444444444403"), ServiceId = s3, CalculationType = "PercentageWithMin", PercentageRate = 0.0150m, MinFeeAmount = 1.00m, Version = 1, EffectiveFromUtc = now, UpdatedAtUtc = now });
        _feeRules.Add(new FeeRule { Id = Guid.Parse("44444444-4444-4444-4444-444444444404"), ServiceId = s4, CalculationType = "Tiered", TierThreshold = 200.00m, TierLowFee = 2.00m, TierHighFee = 4.00m, Version = 1, EffectiveFromUtc = now, UpdatedAtUtc = now });

        var adminId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1");
        var supportId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa2");
        var agentUserId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa3");
        var customerUserId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa4");

        _users[adminId] = new User { Id = adminId, Role = UserRole.Admin, FullName = "System Admin", PhoneNumber = "01000000001", PasswordHash = "DEMO_HASH_ADMIN", IsActive = true, CreatedAtUtc = now };
        _users[supportId] = new User { Id = supportId, Role = UserRole.Support, FullName = "Support Agent", PhoneNumber = "01000000002", PasswordHash = "DEMO_HASH_SUPPORT", IsActive = true, CreatedAtUtc = now };
        _users[agentUserId] = new User { Id = agentUserId, Role = UserRole.Agent, FullName = "Shop Terminal 01", PhoneNumber = "01000000003", PasswordHash = "DEMO_HASH_AGENT", TerminalCode = "TERM-001", IsActive = true, CreatedAtUtc = now };
        _users[customerUserId] = new User { Id = customerUserId, Role = UserRole.Customer, FullName = "Sara Demo", PhoneNumber = "01000000004", EmailAddress = "sara.demo@paylink.local", PasswordHash = "DEMO_HASH_CUSTOMER", IsActive = true, CreatedAtUtc = now };

        var agentAccountId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb3");
        var customerAccountId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb4");

        _accounts[agentAccountId] = new Account { Id = agentAccountId, UserId = agentUserId, Status = AccountStatus.Active, VerificationLevel = VerificationLevel.Verified, CreatedAtUtc = now, UpdatedAtUtc = now };
        _accounts[customerAccountId] = new Account { Id = customerAccountId, UserId = customerUserId, Status = AccountStatus.Active, VerificationLevel = VerificationLevel.Basic, CreatedAtUtc = now, UpdatedAtUtc = now };

        var agentWalletId = Guid.Parse("cccccccc-cccc-cccc-cccc-ccccccccccc3");
        var customerWalletId = Guid.Parse("cccccccc-cccc-cccc-cccc-ccccccccccc4");

        _wallets[agentWalletId] = new Wallet { Id = agentWalletId, AccountId = agentAccountId, Currency = "EGP", CreatedAtUtc = now };
        _wallets[customerWalletId] = new Wallet { Id = customerWalletId, AccountId = customerAccountId, Currency = "EGP", CreatedAtUtc = now };
    }

    public IReadOnlyList<LedgerEntry> GetAllLedgerEntriesSnapshot()
    {
        lock (_ledgerLock)
        {
            return [.. _ledgerEntries];
        }
    }

    public IReadOnlyList<AuditRecord> GetAllAuditRecordsSnapshot()
    {
        lock (_ledgerLock)
        {
            return [.. _auditRecords];
        }
    }

    public void SeedPaymentForTest(
        PaymentSummaryRecord payment,
        IEnumerable<PaymentStateTransitionDto>? transitions = null,
        IEnumerable<PaymentAttemptDto>? attempts = null,
        IEnumerable<PaymentNotificationDto>? notifications = null)
    {
        lock (_catalogLock)
        {
            _payments[payment.Id] = payment;
            if (transitions is not null)
            {
                foreach (var t in transitions)
                {
                    _transitions.Add((payment.Id, t));
                }
            }
            if (attempts is not null)
            {
                foreach (var a in attempts)
                {
                    _paymentAttempts.Add((payment.Id, a));
                }
            }
            if (notifications is not null)
            {
                foreach (var n in notifications)
                {
                    _notifications.Add((payment.Id, n));
                }
            }
        }
    }

    public Task InsertAuditRecordAsync(AuditRecord record, CancellationToken ct = default)
    {
        lock (_ledgerLock)
        {
            _auditRecords.Add(record);
        }
        return Task.CompletedTask;
    }

    public Task<PagedResult<AuditRecord>> SearchAuditRecordsAsync(AuditSearchFilter filter, CancellationToken ct = default)
    {
        List<AuditRecord> snapshot;
        lock (_ledgerLock)
        {
            snapshot = [.. _auditRecords];
        }

        IEnumerable<AuditRecord> query = snapshot;
        if (!string.IsNullOrWhiteSpace(filter.EntityId))
        {
            query = query.Where(a => string.Equals(a.EntityId, filter.EntityId, StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrWhiteSpace(filter.PaymentReference))
        {
            query = query.Where(a =>
                string.Equals(a.EntityId, filter.PaymentReference, StringComparison.OrdinalIgnoreCase) ||
                (a.NewValueJson?.Contains(filter.PaymentReference, StringComparison.OrdinalIgnoreCase) ?? false) ||
                a.Reason.Contains(filter.PaymentReference, StringComparison.OrdinalIgnoreCase));
        }
        if (filter.ActorUserId.HasValue)
        {
            query = query.Where(a => a.ActorUserId == filter.ActorUserId.Value);
        }
        if (!string.IsNullOrWhiteSpace(filter.Action))
        {
            query = query.Where(a => string.Equals(a.Action, filter.Action, StringComparison.OrdinalIgnoreCase));
        }
        if (filter.FromUtc.HasValue)
        {
            query = query.Where(a => a.OccurredAtUtc >= filter.FromUtc.Value);
        }
        if (filter.ToUtc.HasValue)
        {
            query = query.Where(a => a.OccurredAtUtc <= filter.ToUtc.Value);
        }

        var ordered = query.OrderByDescending(a => a.OccurredAtUtc).ToList();
        var page = Math.Max(1, filter.Page);
        var pageSize = Math.Clamp(filter.PageSize, 1, 200);
        var items = ordered.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return Task.FromResult(new PagedResult<AuditRecord>(items, page, pageSize, ordered.Count));
    }

    public Task<User?> GetUserByIdAsync(Guid userId, CancellationToken ct = default)
    {
        _users.TryGetValue(userId, out var user);
        return Task.FromResult(user);
    }

    public Task<User?> GetUserByPhoneAsync(string phoneNumber, CancellationToken ct = default)
    {
        var user = _users.Values.FirstOrDefault(u => string.Equals(u.PhoneNumber, phoneNumber, StringComparison.Ordinal));
        return Task.FromResult(user);
    }

    public Task<(User User, Account Account, Wallet Wallet)?> GetAccountBundleAsync(Guid accountId, CancellationToken ct = default)
    {
        if (!_accounts.TryGetValue(accountId, out var account))
        {
            return Task.FromResult<(User, Account, Wallet)?>(null);
        }
        if (!_users.TryGetValue(account.UserId, out var user))
        {
            return Task.FromResult<(User, Account, Wallet)?>(null);
        }
        var wallet = _wallets.Values.FirstOrDefault(w => w.AccountId == accountId);
        return Task.FromResult(wallet is null ? ((User, Account, Wallet)?)null : (user, account, wallet));
    }

    public Task<OperationResult<(User User, Account Account, Wallet Wallet)>> CreateCustomerAccountAsync(
        User user,
        Account account,
        Wallet wallet,
        AuditRecord auditRecord,
        CancellationToken ct = default)
    {
        lock (_ledgerLock)
        {
            if (_users.Values.Any(u => string.Equals(u.PhoneNumber, user.PhoneNumber, StringComparison.Ordinal)))
            {
                return Task.FromResult(OperationResult<(User, Account, Wallet)>.Fail(
                    "PhoneAlreadyRegistered",
                    "This phone number is already registered.",
                    409));
            }

            _users[user.Id] = user;
            _accounts[account.Id] = account;
            _wallets[wallet.Id] = wallet;
            _auditRecords.Add(auditRecord);
        }

        return Task.FromResult(OperationResult<(User, Account, Wallet)>.Ok((user, account, wallet), 201));
    }

    public async Task<OperationResult<Account>> UpgradeAccountVerificationAsync(
        Guid accountId,
        RequestActor actor,
        string reason,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        var wallet = _wallets.Values.FirstOrDefault(w => w.AccountId == accountId);
        if (wallet is null || !_accounts.TryGetValue(accountId, out var existing))
        {
            return OperationResult<Account>.Fail("AccountNotFound", "Account not found.", 404);
        }

        var walletLock = GetWalletSemaphore(wallet.Id);
        await walletLock.WaitAsync(ct);
        try
        {
            existing = _accounts[accountId];
            if (existing.VerificationLevel == VerificationLevel.Verified)
            {
                return OperationResult<Account>.Ok(existing);
            }

            var updated = existing with
            {
                VerificationLevel = VerificationLevel.Verified,
                UpdatedAtUtc = nowUtc
            };
            _accounts[accountId] = updated;

            lock (_ledgerLock)
            {
                _auditRecords.Add(new AuditRecord
                {
                    Id = Guid.NewGuid(),
                    ActorUserId = actor.UserId,
                    ActorType = actor.ActorType,
                    Action = "AccountVerificationUpgraded",
                    EntityType = "Account",
                    EntityId = accountId.ToString(),
                    OldValueJson = JsonSerializer.Serialize(new { VerificationLevel = existing.VerificationLevel.ToString() }),
                    NewValueJson = JsonSerializer.Serialize(new { VerificationLevel = updated.VerificationLevel.ToString() }),
                    Reason = reason,
                    OccurredAtUtc = nowUtc
                });
            }

            return OperationResult<Account>.Ok(updated);
        }
        finally
        {
            walletLock.Release();
        }
    }

    public Task<WalletBalance?> GetWalletBalanceAsync(Guid accountId, CancellationToken ct = default)
    {
        var wallet = _wallets.Values.FirstOrDefault(w => w.AccountId == accountId);
        if (wallet is null)
        {
            return Task.FromResult<WalletBalance?>(null);
        }

        return Task.FromResult<WalletBalance?>(ComputeBalanceUnsafe(wallet));
    }

    public Task<PagedResult<LedgerEntry>> GetLedgerHistoryAsync(Guid accountId, int page, int pageSize, CancellationToken ct = default)
    {
        var wallet = _wallets.Values.FirstOrDefault(w => w.AccountId == accountId);
        if (wallet is null)
        {
            return Task.FromResult(new PagedResult<LedgerEntry>([], page, pageSize, 0));
        }

        List<LedgerEntry> entries;
        lock (_ledgerLock)
        {
            entries = _ledgerEntries
                .Where(e => e.WalletId == wallet.Id)
                .OrderByDescending(e => e.CreatedAtUtc)
                .ToList();
        }

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 200);
        var paged = entries.Skip((safePage - 1) * safeSize).Take(safeSize).ToList();
        return Task.FromResult(new PagedResult<LedgerEntry>(paged, safePage, safeSize, entries.Count));
    }

    public async Task<OperationResult<TopUpResponse>> CreditTopUpAtomicAsync(
        Guid accountId,
        LedgerEntryType entryType,
        decimal amount,
        Guid? initiatingAgentUserId,
        string auditAction,
        string auditReason,
        object? auditNewValue,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        var wallet = _wallets.Values.FirstOrDefault(w => w.AccountId == accountId);
        if (wallet is null || !_accounts.ContainsKey(accountId))
        {
            return OperationResult<TopUpResponse>.Fail("AccountNotFound", "Customer account not found.", 404);
        }

        var walletLock = GetWalletSemaphore(wallet.Id);
        await walletLock.WaitAsync(ct);
        try
        {
            if (IsAccountBlocked(accountId, nowUtc))
            {
                return OperationResult<TopUpResponse>.Fail(
                    "AccountBlocked",
                    "Account is blocked; top-ups are not permitted.",
                    422);
            }

            var entry = new LedgerEntry
            {
                Id = Guid.NewGuid(),
                WalletId = wallet.Id,
                PaymentId = null,
                InitiatingAgentUserId = initiatingAgentUserId,
                EntryType = entryType,
                AvailableDelta = amount,
                HeldDelta = 0.00m,
                CreatedAtUtc = nowUtc
            };

            var audit = new AuditRecord
            {
                Id = Guid.NewGuid(),
                LedgerEntryId = entry.Id,
                ActorUserId = actor.UserId,
                ActorType = actor.ActorType,
                Action = auditAction,
                EntityType = "Wallet",
                EntityId = wallet.Id.ToString(),
                OldValueJson = null,
                NewValueJson = auditNewValue is null ? null : JsonSerializer.Serialize(auditNewValue),
                Reason = auditReason,
                OccurredAtUtc = nowUtc
            };

            lock (_ledgerLock)
            {
                _ledgerEntries.Add(entry);
                _auditRecords.Add(audit);
            }

            var balance = ComputeBalanceUnsafe(wallet);
            return OperationResult<TopUpResponse>.Ok(new TopUpResponse(entry.Id, wallet.Id, amount, balance, nowUtc));
        }
        finally
        {
            walletLock.Release();
        }
    }

    public async Task<OperationResult<WalletBalance>> HoldFundsAtomicAsync(
        HoldFundsRequest request,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        var wallet = _wallets.Values.FirstOrDefault(w => w.AccountId == request.AccountId);
        if (wallet is null || !_accounts.ContainsKey(request.AccountId))
        {
            return OperationResult<WalletBalance>.Fail("AccountNotFound", "Account or wallet not found.", 404);
        }

        var walletLock = GetWalletSemaphore(wallet.Id);
        await walletLock.WaitAsync(ct);
        try
        {
            if (IsAccountBlocked(request.AccountId, nowUtc))
            {
                return OperationResult<WalletBalance>.Fail("AccountBlocked", "Account is currently blocked.", 422);
            }

            var current = ComputeBalanceUnsafe(wallet);
            if (current.AvailableBalance < request.Amount)
            {
                return OperationResult<WalletBalance>.Fail(
                    "InsufficientFunds",
                    $"Insufficient funds. Available: {current.AvailableBalance:F2} EGP, required: {request.Amount:F2} EGP.",
                    422);
            }

            var holdEntry = new LedgerEntry
            {
                Id = Guid.NewGuid(),
                WalletId = wallet.Id,
                PaymentId = request.PaymentId,
                EntryType = LedgerEntryType.Hold,
                AvailableDelta = -request.Amount,
                HeldDelta = request.Amount,
                CreatedAtUtc = nowUtc,
                PaymentReference = request.PaymentReference
            };

            var audit = new AuditRecord
            {
                Id = Guid.NewGuid(),
                LedgerEntryId = holdEntry.Id,
                ActorUserId = actor.UserId,
                ActorType = actor.ActorType,
                Action = "FundsHeld",
                EntityType = "Payment",
                EntityId = request.PaymentReference,
                NewValueJson = JsonSerializer.Serialize(new { request.Amount, WalletId = wallet.Id }),
                Reason = $"Hold funds for payment {request.PaymentReference}",
                OccurredAtUtc = nowUtc
            };

            lock (_ledgerLock)
            {
                _ledgerEntries.Add(holdEntry);
                _auditRecords.Add(audit);
            }

            var updated = ComputeBalanceUnsafe(wallet);
            return OperationResult<WalletBalance>.Ok(updated);
        }
        finally
        {
            walletLock.Release();
        }
    }

    public async Task<OperationResult<WalletBalance>> FinalizeHoldAtomicAsync(
        FinalizeHoldRequest request,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        var customerWallet = _wallets.Values.FirstOrDefault(w => w.AccountId == request.CustomerAccountId);
        if (customerWallet is null)
        {
            return OperationResult<WalletBalance>.Fail("WalletNotFound", "Customer wallet not found.", 404);
        }

        Wallet? agentWallet = null;
        if (request.InitiatingAgentUserId.HasValue && request.AgentCommissionAmount > 0)
        {
            var agentAccount = _accounts.Values.FirstOrDefault(a => a.UserId == request.InitiatingAgentUserId.Value);
            if (agentAccount is null)
            {
                return OperationResult<WalletBalance>.Fail("AgentWalletNotFound", "Initiating agent account not found.", 404);
            }
            agentWallet = _wallets.Values.FirstOrDefault(w => w.AccountId == agentAccount.Id);
            if (agentWallet is null)
            {
                return OperationResult<WalletBalance>.Fail("AgentWalletNotFound", "Initiating agent wallet not found.", 404);
            }
        }

        // Acquire locks in deterministic Guid order to prevent deadlocks
        var lockIds = agentWallet is null || agentWallet.Id == customerWallet.Id
            ? new[] { customerWallet.Id }
            : new[] { customerWallet.Id, agentWallet.Id }.OrderBy(id => id).ToArray();

        var semaphores = lockIds.Select(GetWalletSemaphore).ToArray();
        foreach (var sem in semaphores)
        {
            await sem.WaitAsync(ct);
        }

        try
        {
            var current = ComputeBalanceUnsafe(customerWallet);
            var totalToFinalize = request.PrincipalAmount + request.FeeAmount;
            if (current.HeldBalance < totalToFinalize)
            {
                return OperationResult<WalletBalance>.Fail(
                    "InsufficientHeldBalance",
                    $"Held balance {current.HeldBalance:F2} EGP is less than required {totalToFinalize:F2} EGP.",
                    409);
            }

            var newEntries = new List<LedgerEntry>();
            var newAudits = new List<AuditRecord>();

            var chargeEntry = new LedgerEntry
            {
                Id = Guid.NewGuid(),
                WalletId = customerWallet.Id,
                PaymentId = request.PaymentId,
                InitiatingAgentUserId = request.InitiatingAgentUserId,
                EntryType = LedgerEntryType.FinalCharge,
                AvailableDelta = 0.00m,
                HeldDelta = -request.PrincipalAmount,
                CreatedAtUtc = nowUtc,
                PaymentReference = request.PaymentReference
            };
            newEntries.Add(chargeEntry);
            newAudits.Add(new AuditRecord
            {
                Id = Guid.NewGuid(),
                LedgerEntryId = chargeEntry.Id,
                ActorUserId = actor.UserId,
                ActorType = actor.ActorType,
                Action = "FinalChargeRecorded",
                EntityType = "Payment",
                EntityId = request.PaymentReference,
                NewValueJson = JsonSerializer.Serialize(new { request.PrincipalAmount }),
                Reason = $"Final charge for payment {request.PaymentReference}",
                OccurredAtUtc = nowUtc
            });

            if (request.FeeAmount > 0)
            {
                var feeEntry = new LedgerEntry
                {
                    Id = Guid.NewGuid(),
                    WalletId = customerWallet.Id,
                    PaymentId = request.PaymentId,
                    InitiatingAgentUserId = request.InitiatingAgentUserId,
                    EntryType = LedgerEntryType.FeeIncome,
                    AvailableDelta = 0.00m,
                    HeldDelta = -request.FeeAmount,
                    CreatedAtUtc = nowUtc,
                    PaymentReference = request.PaymentReference
                };
                newEntries.Add(feeEntry);
                newAudits.Add(new AuditRecord
                {
                    Id = Guid.NewGuid(),
                    LedgerEntryId = feeEntry.Id,
                    ActorUserId = actor.UserId,
                    ActorType = actor.ActorType,
                    Action = "FeeIncomeRecorded",
                    EntityType = "Payment",
                    EntityId = request.PaymentReference,
                    NewValueJson = JsonSerializer.Serialize(new { request.FeeAmount }),
                    Reason = $"Service fee income for payment {request.PaymentReference}",
                    OccurredAtUtc = nowUtc
                });
            }

            if (agentWallet is not null && request.AgentCommissionAmount > 0)
            {
                var commEntry = new LedgerEntry
                {
                    Id = Guid.NewGuid(),
                    WalletId = agentWallet.Id,
                    PaymentId = request.PaymentId,
                    InitiatingAgentUserId = request.InitiatingAgentUserId,
                    EntryType = LedgerEntryType.AgentCommission,
                    AvailableDelta = request.AgentCommissionAmount,
                    HeldDelta = 0.00m,
                    CreatedAtUtc = nowUtc,
                    PaymentReference = request.PaymentReference
                };
                newEntries.Add(commEntry);
                newAudits.Add(new AuditRecord
                {
                    Id = Guid.NewGuid(),
                    LedgerEntryId = commEntry.Id,
                    ActorUserId = request.InitiatingAgentUserId,
                    ActorType = actor.ActorType,
                    Action = "AgentCommissionCredited",
                    EntityType = "Payment",
                    EntityId = request.PaymentReference,
                    NewValueJson = JsonSerializer.Serialize(new { request.AgentCommissionAmount, AgentWalletId = agentWallet.Id }),
                    Reason = $"Agent commission for completed payment {request.PaymentReference}",
                    OccurredAtUtc = nowUtc
                });
            }

            lock (_ledgerLock)
            {
                _ledgerEntries.AddRange(newEntries);
                _auditRecords.AddRange(newAudits);
            }

            return OperationResult<WalletBalance>.Ok(ComputeBalanceUnsafe(customerWallet));
        }
        finally
        {
            for (var i = semaphores.Length - 1; i >= 0; i--)
            {
                semaphores[i].Release();
            }
        }
    }

    public async Task<OperationResult<WalletBalance>> ReleaseHoldAtomicAsync(
        ReleaseHoldRequest request,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        var wallet = _wallets.Values.FirstOrDefault(w => w.AccountId == request.CustomerAccountId);
        if (wallet is null)
        {
            return OperationResult<WalletBalance>.Fail("WalletNotFound", "Customer wallet not found.", 404);
        }

        var walletLock = GetWalletSemaphore(wallet.Id);
        await walletLock.WaitAsync(ct);
        try
        {
            var current = ComputeBalanceUnsafe(wallet);
            if (current.HeldBalance < request.TotalHeldAmount)
            {
                return OperationResult<WalletBalance>.Fail(
                    "InsufficientHeldBalance",
                    $"Held balance {current.HeldBalance:F2} EGP is less than release amount {request.TotalHeldAmount:F2} EGP.",
                    409);
            }

            var entry = new LedgerEntry
            {
                Id = Guid.NewGuid(),
                WalletId = wallet.Id,
                PaymentId = request.PaymentId,
                EntryType = LedgerEntryType.ReleaseHold,
                AvailableDelta = request.TotalHeldAmount,
                HeldDelta = -request.TotalHeldAmount,
                CreatedAtUtc = nowUtc,
                PaymentReference = request.PaymentReference
            };

            var audit = new AuditRecord
            {
                Id = Guid.NewGuid(),
                LedgerEntryId = entry.Id,
                ActorUserId = actor.UserId,
                ActorType = actor.ActorType,
                Action = "HoldReleased",
                EntityType = "Payment",
                EntityId = request.PaymentReference,
                NewValueJson = JsonSerializer.Serialize(new { ReleasedAmount = request.TotalHeldAmount }),
                Reason = request.Reason,
                OccurredAtUtc = nowUtc
            };

            lock (_ledgerLock)
            {
                _ledgerEntries.Add(entry);
                _auditRecords.Add(audit);
            }

            return OperationResult<WalletBalance>.Ok(ComputeBalanceUnsafe(wallet));
        }
        finally
        {
            walletLock.Release();
        }
    }

    public async Task<OperationResult<WalletBalance>> RefundCompletedPaymentAtomicAsync(
        RefundPaymentRequest request,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        var wallet = _wallets.Values.FirstOrDefault(w => w.AccountId == request.CustomerAccountId);
        if (wallet is null)
        {
            return OperationResult<WalletBalance>.Fail("WalletNotFound", "Customer wallet not found.", 404);
        }

        var walletLock = GetWalletSemaphore(wallet.Id);
        await walletLock.WaitAsync(ct);
        try
        {
            var entry = new LedgerEntry
            {
                Id = Guid.NewGuid(),
                WalletId = wallet.Id,
                PaymentId = request.PaymentId,
                EntryType = LedgerEntryType.Refund,
                AvailableDelta = request.Amount,
                HeldDelta = 0.00m,
                CreatedAtUtc = nowUtc,
                PaymentReference = request.PaymentReference
            };

            var audit = new AuditRecord
            {
                Id = Guid.NewGuid(),
                LedgerEntryId = entry.Id,
                ActorUserId = actor.UserId,
                ActorType = actor.ActorType,
                Action = "CompletedPaymentRefunded",
                EntityType = "Payment",
                EntityId = request.PaymentReference,
                NewValueJson = JsonSerializer.Serialize(new { RefundedAmount = request.Amount }),
                Reason = request.Reason,
                OccurredAtUtc = nowUtc
            };

            lock (_ledgerLock)
            {
                _ledgerEntries.Add(entry);
                _auditRecords.Add(audit);
            }

            return OperationResult<WalletBalance>.Ok(ComputeBalanceUnsafe(wallet));
        }
        finally
        {
            walletLock.Release();
        }
    }

    public Task<IReadOnlyList<Biller>> GetBillersAsync(bool includeInactive, CancellationToken ct = default)
    {
        lock (_catalogLock)
        {
            var list = _billers.Values
                .Where(b => includeInactive || b.IsActive)
                .OrderBy(b => b.Name)
                .Select(b => b with
                {
                    Services = _services.Values
                        .Where(s => s.BillerId == b.Id && (includeInactive || s.IsActive))
                        .OrderBy(s => s.Name)
                        .ToList()
                })
                .ToList();
            return Task.FromResult<IReadOnlyList<Biller>>(list);
        }
    }

    public Task<Biller?> GetBillerByIdAsync(Guid billerId, CancellationToken ct = default)
    {
        lock (_catalogLock)
        {
            if (!_billers.TryGetValue(billerId, out var biller))
            {
                return Task.FromResult<Biller?>(null);
            }
            var services = _services.Values.Where(s => s.BillerId == billerId).ToList();
            return Task.FromResult<Biller?>(biller with { Services = services });
        }
    }

    public Task<Biller?> GetBillerByCodeAsync(string code, CancellationToken ct = default)
    {
        lock (_catalogLock)
        {
            var biller = _billers.Values.FirstOrDefault(b => string.Equals(b.Code, code, StringComparison.OrdinalIgnoreCase));
            if (biller is null)
            {
                return Task.FromResult<Biller?>(null);
            }
            var services = _services.Values.Where(s => s.BillerId == biller.Id).ToList();
            return Task.FromResult<Biller?>(biller with { Services = services });
        }
    }

    public Task<OperationResult<Biller>> CreateBillerAsync(Biller biller, AuditRecord audit, CancellationToken ct = default)
    {
        lock (_catalogLock)
        {
            if (_billers.Values.Any(b => string.Equals(b.Code, biller.Code, StringComparison.OrdinalIgnoreCase)))
            {
                return Task.FromResult(OperationResult<Biller>.Fail("DuplicateBillerCode", $"Biller code '{biller.Code}' already exists.", 409));
            }
            _billers[biller.Id] = biller;
        }
        lock (_ledgerLock)
        {
            _auditRecords.Add(audit);
        }
        return Task.FromResult(OperationResult<Biller>.Ok(biller, 201));
    }

    public Task<OperationResult<Biller>> UpdateBillerAsync(Biller biller, AuditRecord audit, CancellationToken ct = default)
    {
        lock (_catalogLock)
        {
            if (!_billers.ContainsKey(biller.Id))
            {
                return Task.FromResult(OperationResult<Biller>.Fail("BillerNotFound", "Biller not found.", 404));
            }
            _billers[biller.Id] = biller;
        }
        lock (_ledgerLock)
        {
            _auditRecords.Add(audit);
        }
        return Task.FromResult(OperationResult<Biller>.Ok(biller));
    }

    public Task<BillerServiceItem?> GetServiceByIdAsync(Guid serviceId, CancellationToken ct = default)
    {
        lock (_catalogLock)
        {
            _services.TryGetValue(serviceId, out var service);
            return Task.FromResult(service);
        }
    }

    public Task<OperationResult<BillerServiceItem>> CreateServiceAsync(BillerServiceItem service, AuditRecord audit, CancellationToken ct = default)
    {
        lock (_catalogLock)
        {
            if (!_billers.ContainsKey(service.BillerId))
            {
                return Task.FromResult(OperationResult<BillerServiceItem>.Fail("BillerNotFound", "Biller not found.", 404));
            }
            _services[service.Id] = service;
        }
        lock (_ledgerLock)
        {
            _auditRecords.Add(audit);
        }
        return Task.FromResult(OperationResult<BillerServiceItem>.Ok(service, 201));
    }

    public Task<OperationResult<BillerServiceItem>> UpdateServiceAsync(BillerServiceItem service, AuditRecord audit, CancellationToken ct = default)
    {
        lock (_catalogLock)
        {
            if (!_services.ContainsKey(service.Id))
            {
                return Task.FromResult(OperationResult<BillerServiceItem>.Fail("ServiceNotFound", "Service not found.", 404));
            }
            _services[service.Id] = service;
        }
        lock (_ledgerLock)
        {
            _auditRecords.Add(audit);
        }
        return Task.FromResult(OperationResult<BillerServiceItem>.Ok(service));
    }

    public Task<IReadOnlyList<PaymentLimit>> GetPaymentLimitsAsync(CancellationToken ct = default)
    {
        lock (_catalogLock)
        {
            return Task.FromResult<IReadOnlyList<PaymentLimit>>(_paymentLimits.Values.OrderBy(p => p.DailyLimitAmount).ToList());
        }
    }

    public Task<PaymentLimit?> GetPaymentLimitByLevelAsync(string verificationLevel, CancellationToken ct = default)
    {
        lock (_catalogLock)
        {
            _paymentLimits.TryGetValue(verificationLevel, out var limit);
            return Task.FromResult(limit);
        }
    }

    public Task<OperationResult<PaymentLimit>> UpdatePaymentLimitAsync(
        string verificationLevel,
        decimal minAmount,
        decimal maxAmount,
        decimal dailyLimitAmount,
        int expectedVersion,
        AuditRecord audit,
        CancellationToken ct = default)
    {
        PaymentLimit updated;
        lock (_catalogLock)
        {
            if (!_paymentLimits.TryGetValue(verificationLevel, out var current))
            {
                return Task.FromResult(OperationResult<PaymentLimit>.Fail("LimitNotFound", $"Payment limit '{verificationLevel}' not found.", 404));
            }
            if (current.Version != expectedVersion)
            {
                return Task.FromResult(OperationResult<PaymentLimit>.Fail("ConcurrencyConflict", $"Limit version mismatch: expected {expectedVersion}, current is {current.Version}.", 409));
            }
            if (string.Equals(verificationLevel, "Basic", StringComparison.OrdinalIgnoreCase)
                && _paymentLimits.TryGetValue("Verified", out var verified)
                && dailyLimitAmount > verified.DailyLimitAmount)
            {
                return Task.FromResult(OperationResult<PaymentLimit>.Fail("InvalidLimit", "Basic daily limit cannot exceed Verified daily limit.", 400));
            }
            if (string.Equals(verificationLevel, "Verified", StringComparison.OrdinalIgnoreCase)
                && _paymentLimits.TryGetValue("Basic", out var basic)
                && dailyLimitAmount < basic.DailyLimitAmount)
            {
                return Task.FromResult(OperationResult<PaymentLimit>.Fail("InvalidLimit", "Verified daily limit cannot be lower than Basic daily limit.", 400));
            }

            updated = current with
            {
                MinPaymentAmount = minAmount,
                MaxPaymentAmount = maxAmount,
                DailyLimitAmount = dailyLimitAmount,
                Version = current.Version + 1
            };
            _paymentLimits[verificationLevel] = updated;
        }

        lock (_ledgerLock)
        {
            _auditRecords.Add(audit);
        }

        return Task.FromResult(OperationResult<PaymentLimit>.Ok(updated));
    }

    public Task<FeeRule?> GetActiveFeeRuleAsync(Guid serviceId, CancellationToken ct = default)
    {
        lock (_catalogLock)
        {
            var rule = _feeRules.FirstOrDefault(r => r.ServiceId == serviceId && r.EffectiveToUtc is null);
            return Task.FromResult(rule);
        }
    }

    public Task<OperationResult<FeeRule>> UpdateFeeRuleAsync(
        Guid serviceId,
        UpdateFeeRuleRequest request,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        FeeRule newRule;
        AuditRecord audit;
        lock (_catalogLock)
        {
            if (!_services.ContainsKey(serviceId))
            {
                return Task.FromResult(OperationResult<FeeRule>.Fail("ServiceNotFound", "Service not found.", 404));
            }

            var currentIdx = _feeRules.FindIndex(r => r.ServiceId == serviceId && r.EffectiveToUtc is null);
            if (currentIdx < 0)
            {
                return Task.FromResult(OperationResult<FeeRule>.Fail("FeeRuleNotFound", "Active fee rule not found.", 404));
            }

            var current = _feeRules[currentIdx];
            if (current.Version != request.ExpectedVersion)
            {
                return Task.FromResult(OperationResult<FeeRule>.Fail("ConcurrencyConflict", $"Fee rule version mismatch: expected {request.ExpectedVersion}, current is {current.Version}.", 409));
            }

            _feeRules[currentIdx] = current with { EffectiveToUtc = nowUtc, UpdatedAtUtc = nowUtc };
            newRule = new FeeRule
            {
                Id = Guid.NewGuid(),
                ServiceId = serviceId,
                CalculationType = request.CalculationType,
                FixedAmount = request.FixedAmount,
                PercentageRate = request.PercentageRate,
                MinFeeAmount = request.MinFeeAmount,
                TierThreshold = request.TierThreshold,
                TierLowFee = request.TierLowFee,
                TierHighFee = request.TierHighFee,
                Version = current.Version + 1,
                EffectiveFromUtc = nowUtc,
                EffectiveToUtc = null,
                UpdatedAtUtc = nowUtc
            };
            _feeRules.Add(newRule);

            audit = new AuditRecord
            {
                Id = Guid.NewGuid(),
                ActorUserId = actor.UserId,
                ActorType = actor.ActorType,
                Action = "FeeRuleUpdated",
                EntityType = "FeeRule",
                EntityId = serviceId.ToString(),
                OldValueJson = JsonSerializer.Serialize(current),
                NewValueJson = JsonSerializer.Serialize(newRule),
                Reason = request.Reason,
                OccurredAtUtc = nowUtc
            };
        }

        lock (_ledgerLock)
        {
            _auditRecords.Add(audit);
        }

        return Task.FromResult(OperationResult<FeeRule>.Ok(newRule));
    }

    public Task<Promotion> CreatePromotionAsync(Promotion promotion, AuditRecord audit, CancellationToken ct = default)
    {
        lock (_catalogLock)
        {
            _promotions.Add(promotion);
        }
        lock (_ledgerLock)
        {
            _auditRecords.Add(audit);
        }
        return Task.FromResult(promotion);
    }

    public Task<SystemConfigurationItem?> GetSystemConfigAsync(string configKey, CancellationToken ct = default)
    {
        lock (_catalogLock)
        {
            _systemConfigs.TryGetValue(configKey, out var item);
            return Task.FromResult(item);
        }
    }

    public Task<OperationResult<SystemConfigurationItem>> UpdateSystemConfigAsync(
        string configKey,
        string configValue,
        int expectedVersion,
        AuditRecord audit,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        SystemConfigurationItem updated;
        lock (_catalogLock)
        {
            if (!_systemConfigs.TryGetValue(configKey, out var current))
            {
                return Task.FromResult(OperationResult<SystemConfigurationItem>.Fail("ConfigNotFound", $"Configuration key '{configKey}' not found.", 404));
            }
            if (current.Version != expectedVersion)
            {
                return Task.FromResult(OperationResult<SystemConfigurationItem>.Fail("ConcurrencyConflict", $"Config version mismatch: expected {expectedVersion}, current is {current.Version}.", 409));
            }
            updated = current with { ConfigValue = configValue, Version = current.Version + 1, UpdatedAtUtc = nowUtc };
            _systemConfigs[configKey] = updated;
        }
        lock (_ledgerLock)
        {
            _auditRecords.Add(audit);
        }
        return Task.FromResult(OperationResult<SystemConfigurationItem>.Ok(updated));
    }

    public Task<PaymentSearchResponse?> SearchPaymentByReferenceAsync(string reference, CancellationToken ct = default)
    {
        PaymentSummaryRecord? payment;
        List<PaymentStateTransitionDto> transitions;
        List<PaymentAttemptDto> attempts;
        List<PaymentNotificationDto> notifications;

        lock (_catalogLock)
        {
            payment = _payments.Values.FirstOrDefault(p =>
                string.Equals(p.PaymentReference, reference, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.BillerReference, reference, StringComparison.OrdinalIgnoreCase));

            if (payment is null)
            {
                return Task.FromResult<PaymentSearchResponse?>(null);
            }

            transitions = _transitions.Where(t => t.PaymentId == payment.Id).Select(t => t.Transition).OrderBy(t => t.TransitionedAtUtc).ToList();
            attempts = _paymentAttempts.Where(a => a.PaymentId == payment.Id).Select(a => a.Attempt).OrderBy(a => a.AttemptedAtUtc).ToList();
            notifications = _notifications.Where(n => n.PaymentId == payment.Id).Select(n => n.Notification).OrderBy(n => n.CreatedAtUtc).ToList();
        }

        List<LedgerEntry> ledger;
        lock (_ledgerLock)
        {
            ledger = _ledgerEntries.Where(l => l.PaymentId == payment.Id).OrderBy(l => l.CreatedAtUtc).ToList();
        }

        return Task.FromResult<PaymentSearchResponse?>(new PaymentSearchResponse(payment, transitions, ledger, attempts, notifications));
    }

    public async Task<OperationResult<AccountBlockActionResponse>> BlockAccountAtomicAsync(
        Guid accountId,
        string reason,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        var wallet = _wallets.Values.FirstOrDefault(w => w.AccountId == accountId);
        if (wallet is null || !_accounts.TryGetValue(accountId, out var existing))
        {
            return OperationResult<AccountBlockActionResponse>.Fail("AccountNotFound", "Account not found.", 404);
        }

        var walletLock = GetWalletSemaphore(wallet.Id);
        await walletLock.WaitAsync(ct);
        try
        {
            existing = _accounts[accountId];
            if (existing.Status == AccountStatus.Blocked)
            {
                return OperationResult<AccountBlockActionResponse>.Fail(
                    "AlreadyBlocked",
                    "Account is already blocked.",
                    409);
            }

            var block = new AccountBlock
            {
                Id = Guid.NewGuid(),
                AccountId = accountId,
                BlockType = BlockType.SupportManual,
                Reason = reason,
                BlockedByUserId = actor.UserId,
                BlockedAtUtc = nowUtc
            };

            lock (_ledgerLock)
            {
                _accountBlocks.Add(block);
                _accounts[accountId] = existing with { Status = AccountStatus.Blocked, UpdatedAtUtc = nowUtc };
                _auditRecords.Add(new AuditRecord
                {
                    Id = Guid.NewGuid(),
                    ActorUserId = actor.UserId,
                    ActorType = actor.ActorType,
                    Action = "AccountBlocked",
                    EntityType = "Account",
                    EntityId = accountId.ToString(),
                    OldValueJson = JsonSerializer.Serialize(new { Status = existing.Status.ToString() }),
                    NewValueJson = JsonSerializer.Serialize(new { Status = AccountStatus.Blocked.ToString(), block.Id }),
                    Reason = reason,
                    OccurredAtUtc = nowUtc
                });
            }

            return OperationResult<AccountBlockActionResponse>.Ok(new AccountBlockActionResponse(
                accountId,
                AccountStatus.Blocked,
                block.Id,
                "Account blocked successfully.",
                nowUtc));
        }
        finally
        {
            walletLock.Release();
        }
    }

    public async Task<OperationResult<AccountBlockActionResponse>> UnblockAccountAtomicAsync(
        Guid accountId,
        string reason,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        var wallet = _wallets.Values.FirstOrDefault(w => w.AccountId == accountId);
        if (wallet is null || !_accounts.TryGetValue(accountId, out var existing))
        {
            return OperationResult<AccountBlockActionResponse>.Fail("AccountNotFound", "Account not found.", 404);
        }

        var walletLock = GetWalletSemaphore(wallet.Id);
        await walletLock.WaitAsync(ct);
        try
        {
            existing = _accounts[accountId];
            bool hasActiveBlock;
            lock (_ledgerLock)
            {
                hasActiveBlock = existing.Status == AccountStatus.Blocked ||
                                 _accountBlocks.Any(b => b.AccountId == accountId && b.IsEffective(nowUtc));
            }

            if (!hasActiveBlock)
            {
                return OperationResult<AccountBlockActionResponse>.Fail(
                    "AlreadyActive",
                    "Account is already active with no active blocks.",
                    409);
            }

            lock (_ledgerLock)
            {
                for (var i = 0; i < _accountBlocks.Count; i++)
                {
                    if (_accountBlocks[i].AccountId == accountId && _accountBlocks[i].UnblockedAtUtc is null)
                    {
                        _accountBlocks[i] = _accountBlocks[i] with
                        {
                            UnblockedAtUtc = nowUtc,
                            UnblockedByUserId = actor.UserId
                        };
                    }
                }

                _accounts[accountId] = existing with { Status = AccountStatus.Active, UpdatedAtUtc = nowUtc };
                _auditRecords.Add(new AuditRecord
                {
                    Id = Guid.NewGuid(),
                    ActorUserId = actor.UserId,
                    ActorType = actor.ActorType,
                    Action = "AccountUnblocked",
                    EntityType = "Account",
                    EntityId = accountId.ToString(),
                    OldValueJson = JsonSerializer.Serialize(new { Status = existing.Status.ToString() }),
                    NewValueJson = JsonSerializer.Serialize(new { Status = AccountStatus.Active.ToString() }),
                    Reason = reason,
                    OccurredAtUtc = nowUtc
                });
            }

            return OperationResult<AccountBlockActionResponse>.Ok(new AccountBlockActionResponse(
                accountId,
                AccountStatus.Active,
                null,
                "Account unblocked and any velocity blocks cleared.",
                nowUtc));
        }
        finally
        {
            walletLock.Release();
        }
    }

    public Task<IReadOnlyList<AccountBlock>> GetAccountBlocksAsync(Guid accountId, CancellationToken ct = default)
    {
        lock (_ledgerLock)
        {
            var list = _accountBlocks.Where(b => b.AccountId == accountId).OrderByDescending(b => b.BlockedAtUtc).ToList();
            return Task.FromResult<IReadOnlyList<AccountBlock>>(list);
        }
    }

    public async Task<OperationResult<ApproveRefundResponse>> ApproveCompletedPaymentRefundAtomicAsync(
        string paymentReference,
        string reason,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        PaymentSummaryRecord? payment;
        lock (_catalogLock)
        {
            payment = _payments.Values.FirstOrDefault(p =>
                string.Equals(p.PaymentReference, paymentReference, StringComparison.OrdinalIgnoreCase));
        }

        if (payment is null)
        {
            return OperationResult<ApproveRefundResponse>.Fail("PaymentNotFound", $"Payment '{paymentReference}' not found.", 404);
        }
        if (!string.Equals(payment.State, "Completed", StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult<ApproveRefundResponse>.Fail(
                "InvalidStateForRefund",
                $"Only Completed payments can be refunded via support approval. Current state: '{payment.State}'.",
                409);
        }

        var refundResult = await RefundCompletedPaymentAtomicAsync(
            new RefundPaymentRequest(payment.InitiatingAgentAccountId ?? payment.CustomerAccountId, payment.Id, payment.PaymentReference, payment.TotalAmount, reason),
            actor,
            nowUtc,
            ct);

        if (!refundResult.IsSuccess)
        {
            return OperationResult<ApproveRefundResponse>.Fail(refundResult.ErrorCode!, refundResult.ErrorMessage!, refundResult.HttpStatus);
        }

        lock (_catalogLock)
        {
            _payments[payment.Id] = payment with { State = "Refunded", UpdatedAtUtc = nowUtc };
            _transitions.Add((payment.Id, new PaymentStateTransitionDto(
                Guid.NewGuid(),
                "Completed",
                "Refunded",
                reason,
                nowUtc)));
            for (var i = 0; i < _refundRequests.Count; i++)
            {
                if (_refundRequests[i].PaymentId == payment.Id && _refundRequests[i].Status == RefundRequestStatus.Pending)
                {
                    _refundRequests[i] = _refundRequests[i] with
                    {
                        Status = RefundRequestStatus.Approved,
                        ResolvedAtUtc = nowUtc,
                        ResolvedByUserId = actor.UserId,
                        ResolutionNote = reason
                    };
                }
            }
        }

        return OperationResult<ApproveRefundResponse>.Ok(new ApproveRefundResponse(
            payment.Id,
            payment.PaymentReference,
            payment.TotalAmount,
            refundResult.Value!,
            nowUtc));
    }

    public Task<OperationResult<RefundRequestRecord>> CreateRefundRequestAtomicAsync(
        string paymentReference,
        string reason,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        RefundRequestRecord record;
        lock (_catalogLock)
        {
            var payment = _payments.Values.FirstOrDefault(p =>
                string.Equals(p.PaymentReference, paymentReference, StringComparison.OrdinalIgnoreCase));
            if (payment is null)
            {
                return Task.FromResult(OperationResult<RefundRequestRecord>.Fail(
                    "PaymentNotFound",
                    $"Payment '{paymentReference}' not found.",
                    404));
            }

            if (!_accounts.TryGetValue(payment.CustomerAccountId, out var account) || account.UserId != actor.UserId)
            {
                lock (_ledgerLock)
                {
                    _auditRecords.Add(new AuditRecord
                    {
                        Id = Guid.NewGuid(),
                        ActorUserId = actor.UserId,
                        ActorType = actor.ActorType,
                        Action = "AccessDenied",
                        EntityType = "Payment",
                        EntityId = payment.PaymentReference,
                        Reason = "Customer attempted to request refund for another customer's payment.",
                        OccurredAtUtc = nowUtc
                    });
                }

                return Task.FromResult(OperationResult<RefundRequestRecord>.Fail(
                    "Forbidden",
                    "You can only request a refund for your own payments.",
                    403));
            }

            if (!string.Equals(payment.State, "Completed", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(OperationResult<RefundRequestRecord>.Fail(
                    "InvalidStateForRefund",
                    $"Only Completed payments can be requested for refund. Current state: '{payment.State}'.",
                    409));
            }

            if (_refundRequests.Any(r => r.PaymentId == payment.Id && r.Status == RefundRequestStatus.Pending))
            {
                return Task.FromResult(OperationResult<RefundRequestRecord>.Fail(
                    "DuplicateRefundRequest",
                    $"A pending refund request already exists for payment '{payment.PaymentReference}'.",
                    409));
            }

            record = new RefundRequestRecord
            {
                Id = Guid.NewGuid(),
                PaymentId = payment.Id,
                PaymentReference = payment.PaymentReference,
                CustomerAccountId = payment.CustomerAccountId,
                RequestedByUserId = actor.UserId,
                Reason = reason,
                Status = RefundRequestStatus.Pending,
                CreatedAtUtc = nowUtc
            };
            _refundRequests.Add(record);
        }

        lock (_ledgerLock)
        {
            _auditRecords.Add(new AuditRecord
            {
                Id = Guid.NewGuid(),
                ActorUserId = actor.UserId,
                ActorType = actor.ActorType,
                Action = "RefundRequested",
                EntityType = "Payment",
                EntityId = record.PaymentReference,
                NewValueJson = JsonSerializer.Serialize(new { record.Id, record.Status, record.Reason }),
                Reason = reason,
                OccurredAtUtc = nowUtc
            });
        }

        return Task.FromResult(OperationResult<RefundRequestRecord>.Ok(record, 201));
    }

    public Task<IReadOnlyList<RefundRequestRecord>> GetRefundRequestsAsync(
        RefundRequestStatus? status,
        CancellationToken ct = default)
    {
        lock (_catalogLock)
        {
            IEnumerable<RefundRequestRecord> query = _refundRequests;
            if (status.HasValue)
            {
                query = query.Where(r => r.Status == status.Value);
            }
            return Task.FromResult<IReadOnlyList<RefundRequestRecord>>(
                query.OrderByDescending(r => r.CreatedAtUtc).ToList());
        }
    }

    public Task<DailyTotalsReport> GetDailyTotalsAsync(
        DateOnly cairoDate,
        DateTime windowStartUtc,
        DateTime windowEndUtc,
        CancellationToken ct = default)
    {
        List<BillerDailyTotalDto> byBiller;
        lock (_catalogLock)
        {
            var dayPayments = _payments.Values
                .Where(p => p.CreatedAtUtc >= windowStartUtc && p.CreatedAtUtc < windowEndUtc)
                .ToList();

            byBiller = dayPayments
                .GroupBy(p => p.BillerCode, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var first = g.First();
                    var billerId = _services.TryGetValue(first.ServiceId, out var svc)
                        ? svc.BillerId
                        : _billers.Values.FirstOrDefault(b => string.Equals(b.Code, first.BillerCode, StringComparison.OrdinalIgnoreCase))?.Id ?? Guid.Empty;

                    return new BillerDailyTotalDto(
                        billerId,
                        first.BillerCode,
                        first.BillerName,
                        g.Count(),
                        g.Count(p => string.Equals(p.State, "Completed", StringComparison.OrdinalIgnoreCase)),
                        g.Count(p => string.Equals(p.State, "Failed", StringComparison.OrdinalIgnoreCase)),
                        g.Where(p => string.Equals(p.State, "Completed", StringComparison.OrdinalIgnoreCase)).Sum(p => p.PrincipalAmount),
                        g.Where(p => string.Equals(p.State, "Completed", StringComparison.OrdinalIgnoreCase)).Sum(p => p.FeeAmount),
                        g.Where(p => string.Equals(p.State, "Completed", StringComparison.OrdinalIgnoreCase)).Sum(p => p.AgentCommissionAmount));
                })
                .OrderBy(b => b.BillerCode, StringComparer.Ordinal)
                .ToList();
        }

        var report = new DailyTotalsReport(
            cairoDate.ToString("yyyy-MM-dd"),
            "Africa/Cairo",
            windowStartUtc,
            windowEndUtc,
            byBiller.Sum(b => b.TotalPaymentCount),
            byBiller.Sum(b => b.CompletedCount),
            byBiller.Sum(b => b.FailedCount),
            byBiller.Sum(b => b.CompletedVolume),
            byBiller.Sum(b => b.TotalFeeIncome),
            byBiller.Sum(b => b.TotalAgentCommissionPaid),
            byBiller);

        return Task.FromResult(report);
    }

    private SemaphoreSlim GetWalletSemaphore(Guid walletId) =>
        _walletLocks.GetOrAdd(walletId, _ => new SemaphoreSlim(1, 1));

    private bool IsAccountBlocked(Guid accountId, DateTime nowUtc)
    {
        if (_accounts.TryGetValue(accountId, out var acc) && acc.Status == AccountStatus.Blocked)
        {
            return true;
        }
        lock (_ledgerLock)
        {
            return _accountBlocks.Any(b => b.AccountId == accountId && b.IsEffective(nowUtc));
        }
    }

    private WalletBalance ComputeBalanceUnsafe(Wallet wallet)
    {
        lock (_ledgerLock)
        {
            var available = 0.00m;
            var held = 0.00m;
            foreach (var entry in _ledgerEntries)
            {
                if (entry.WalletId == wallet.Id)
                {
                    available += entry.AvailableDelta;
                    held += entry.HeldDelta;
                }
            }
            return new WalletBalance(wallet.Id, wallet.AccountId, wallet.Currency, available, held);
        }
    }
}
