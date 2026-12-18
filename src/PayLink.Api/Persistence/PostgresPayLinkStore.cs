using System.Data;
using System.Text;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Modules.Audit;
using PayLink.Api.Modules.BillerCatalog;
using PayLink.Api.Modules.Support;
using PayLink.Api.Shared;

namespace PayLink.Api.Persistence;

/// <summary>
/// PostgreSQL implementation of IPayLinkStore using Npgsql, ACID transactions,
/// and pessimistic row-level locking (SELECT ... FOR UPDATE) to guarantee zero negative balances.
/// </summary>
public sealed partial class PostgresPayLinkStore(string connectionString) : IPayLinkStore
{
    public async Task InsertAuditRecordAsync(AuditRecord record, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await InsertAuditCoreAsync(conn, null, record, ct);
    }

    public async Task<PagedResult<AuditRecord>> SearchAuditRecordsAsync(AuditSearchFilter filter, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);

        var where = new StringBuilder("WHERE 1=1");
        await using var countCmd = new NpgsqlCommand { Connection = conn };
        await using var dataCmd = new NpgsqlCommand { Connection = conn };

        void AddFilter(string clause, string paramName, object value)
        {
            where.Append(' ').Append(clause);
            countCmd.Parameters.AddWithValue(paramName, value);
            dataCmd.Parameters.AddWithValue(paramName, value);
        }

        if (!string.IsNullOrWhiteSpace(filter.EntityId))
        {
            AddFilter("AND \"EntityId\" ILIKE @entityId", "entityId", filter.EntityId);
        }
        if (!string.IsNullOrWhiteSpace(filter.PaymentReference))
        {
            AddFilter("AND (\"EntityId\" ILIKE @payRef OR \"Reason\" ILIKE @payRefLike OR \"NewValueJson\" ILIKE @payRefLike)", "payRef", filter.PaymentReference);
            countCmd.Parameters.AddWithValue("payRefLike", $"%{filter.PaymentReference}%");
            dataCmd.Parameters.AddWithValue("payRefLike", $"%{filter.PaymentReference}%");
        }
        if (filter.ActorUserId.HasValue)
        {
            AddFilter("AND \"ActorUserId\" = @actorUserId", "actorUserId", filter.ActorUserId.Value);
        }
        if (!string.IsNullOrWhiteSpace(filter.Action))
        {
            AddFilter("AND \"Action\" ILIKE @action", "action", filter.Action);
        }
        if (filter.FromUtc.HasValue)
        {
            AddFilter("AND \"OccurredAtUtc\" >= @fromUtc", "fromUtc", filter.FromUtc.Value);
        }
        if (filter.ToUtc.HasValue)
        {
            AddFilter("AND \"OccurredAtUtc\" <= @toUtc", "toUtc", filter.ToUtc.Value);
        }

        countCmd.CommandText = $"SELECT COUNT(*) FROM \"AuditRecords\" {where};";
        var total = Convert.ToInt32(await countCmd.ExecuteScalarAsync(ct));

        var page = Math.Max(1, filter.Page);
        var pageSize = Math.Clamp(filter.PageSize, 1, 200);
        dataCmd.CommandText = $"""
            SELECT "Id", "LedgerEntryId", "ActorUserId", "ActorType", "Action", "EntityType", "EntityId",
                   "OldValueJson", "NewValueJson", "Reason", "OccurredAtUtc"
            FROM "AuditRecords"
            {where}
            ORDER BY "OccurredAtUtc" DESC
            LIMIT @limit OFFSET @offset;
            """;
        dataCmd.Parameters.AddWithValue("limit", pageSize);
        dataCmd.Parameters.AddWithValue("offset", (page - 1) * pageSize);

        var items = new List<AuditRecord>();
        await using var reader = await dataCmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            items.Add(new AuditRecord
            {
                Id = reader.GetGuid(0),
                LedgerEntryId = reader.IsDBNull(1) ? null : reader.GetGuid(1),
                ActorUserId = reader.IsDBNull(2) ? null : reader.GetGuid(2),
                ActorType = reader.GetString(3),
                Action = reader.GetString(4),
                EntityType = reader.GetString(5),
                EntityId = reader.GetString(6),
                OldValueJson = reader.IsDBNull(7) ? null : reader.GetString(7),
                NewValueJson = reader.IsDBNull(8) ? null : reader.GetString(8),
                Reason = reader.GetString(9),
                OccurredAtUtc = reader.GetDateTime(10)
            });
        }

        return new PagedResult<AuditRecord>(items, page, pageSize, total);
    }

    public async Task<User?> GetUserByIdAsync(Guid userId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT "Id", "Role", "FullName", "PhoneNumber", "PasswordHash", "TerminalCode", "IsActive", "CreatedAtUtc", "EmailAddress"
            FROM "Users" WHERE "Id" = @id;
            """, conn);
        cmd.Parameters.AddWithValue("id", userId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? MapUser(reader) : null;
    }

    public async Task<User?> GetUserByPhoneAsync(string phoneNumber, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT "Id", "Role", "FullName", "PhoneNumber", "PasswordHash", "TerminalCode", "IsActive", "CreatedAtUtc", "EmailAddress"
            FROM "Users" WHERE "PhoneNumber" = @phone;
            """, conn);
        cmd.Parameters.AddWithValue("phone", phoneNumber);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? MapUser(reader) : null;
    }

    public async Task<(User User, Account Account, Wallet Wallet)?> GetAccountBundleAsync(Guid accountId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT u."Id", u."Role", u."FullName", u."PhoneNumber", u."PasswordHash", u."TerminalCode", u."IsActive", u."CreatedAtUtc", u."EmailAddress",
                   a."Id", a."UserId", a."Status", a."VerificationLevel", a."CreatedAtUtc", a."UpdatedAtUtc",
                   w."Id", w."AccountId", w."Currency", w."CreatedAtUtc"
            FROM "Accounts" a
            JOIN "Users" u ON u."Id" = a."UserId"
            JOIN "Wallets" w ON w."AccountId" = a."Id"
            WHERE a."Id" = @accountId;
            """, conn);
        cmd.Parameters.AddWithValue("accountId", accountId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        var user = MapUser(reader, 0);
        var account = new Account
        {
            Id = reader.GetGuid(9),
            UserId = reader.GetGuid(10),
            Status = Enum.Parse<AccountStatus>(reader.GetString(11)),
            VerificationLevel = Enum.Parse<VerificationLevel>(reader.GetString(12)),
            CreatedAtUtc = reader.GetDateTime(13),
            UpdatedAtUtc = reader.GetDateTime(14)
        };
        var wallet = new Wallet
        {
            Id = reader.GetGuid(15),
            AccountId = reader.GetGuid(16),
            Currency = reader.GetString(17).Trim(),
            CreatedAtUtc = reader.GetDateTime(18)
        };
        return (user, account, wallet);
    }

    public async Task<OperationResult<(User User, Account Account, Wallet Wallet)>> CreateCustomerAccountAsync(
        User user,
        Account account,
        Wallet wallet,
        AuditRecord auditRecord,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await using (var userCmd = new NpgsqlCommand("""
                INSERT INTO "Users" ("Id", "Role", "FullName", "PhoneNumber", "PasswordHash", "TerminalCode", "IsActive", "CreatedAtUtc", "EmailAddress")
                VALUES (@id, @role, @fullName, @phone, @passwordHash, @terminalCode, @isActive, @createdAt, @email);
                """, conn, tx))
            {
                userCmd.Parameters.AddWithValue("id", user.Id);
                userCmd.Parameters.AddWithValue("role", user.Role.ToString());
                userCmd.Parameters.AddWithValue("fullName", user.FullName);
                userCmd.Parameters.AddWithValue("phone", user.PhoneNumber);
                userCmd.Parameters.AddWithValue("passwordHash", user.PasswordHash);
                userCmd.Parameters.AddWithValue("terminalCode", (object?)user.TerminalCode ?? DBNull.Value);
                userCmd.Parameters.AddWithValue("isActive", user.IsActive);
                userCmd.Parameters.AddWithValue("createdAt", user.CreatedAtUtc);
                userCmd.Parameters.AddWithValue("email", (object?)user.EmailAddress ?? DBNull.Value);
                await userCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var accCmd = new NpgsqlCommand("""
                INSERT INTO "Accounts" ("Id", "UserId", "Status", "VerificationLevel", "CreatedAtUtc", "UpdatedAtUtc")
                VALUES (@id, @userId, @status, @level, @createdAt, @updatedAt);
                """, conn, tx))
            {
                accCmd.Parameters.AddWithValue("id", account.Id);
                accCmd.Parameters.AddWithValue("userId", account.UserId);
                accCmd.Parameters.AddWithValue("status", account.Status.ToString());
                accCmd.Parameters.AddWithValue("level", account.VerificationLevel.ToString());
                accCmd.Parameters.AddWithValue("createdAt", account.CreatedAtUtc);
                accCmd.Parameters.AddWithValue("updatedAt", account.UpdatedAtUtc);
                await accCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var walletCmd = new NpgsqlCommand("""
                INSERT INTO "Wallets" ("Id", "AccountId", "Currency", "CreatedAtUtc")
                VALUES (@id, @accountId, @currency, @createdAt);
                """, conn, tx))
            {
                walletCmd.Parameters.AddWithValue("id", wallet.Id);
                walletCmd.Parameters.AddWithValue("accountId", wallet.AccountId);
                walletCmd.Parameters.AddWithValue("currency", wallet.Currency);
                walletCmd.Parameters.AddWithValue("createdAt", wallet.CreatedAtUtc);
                await walletCmd.ExecuteNonQueryAsync(ct);
            }

            await InsertAuditCoreAsync(conn, tx, auditRecord, ct);
            await tx.CommitAsync(ct);
            return OperationResult<(User, Account, Wallet)>.Ok((user, account, wallet), 201);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await tx.RollbackAsync(ct);
            return OperationResult<(User, Account, Wallet)>.Fail("PhoneAlreadyRegistered", "This phone number is already registered.", 409);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<OperationResult<Account>> UpgradeAccountVerificationAsync(
        Guid accountId,
        RequestActor actor,
        string reason,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            Account? existing = null;
            await using (var selectCmd = new NpgsqlCommand("""
                SELECT "Id", "UserId", "Status", "VerificationLevel", "CreatedAtUtc", "UpdatedAtUtc"
                FROM "Accounts" WHERE "Id" = @id FOR UPDATE;
                """, conn, tx))
            {
                selectCmd.Parameters.AddWithValue("id", accountId);
                await using var reader = await selectCmd.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    existing = new Account
                    {
                        Id = reader.GetGuid(0),
                        UserId = reader.GetGuid(1),
                        Status = Enum.Parse<AccountStatus>(reader.GetString(2)),
                        VerificationLevel = Enum.Parse<VerificationLevel>(reader.GetString(3)),
                        CreatedAtUtc = reader.GetDateTime(4),
                        UpdatedAtUtc = reader.GetDateTime(5)
                    };
                }
            }

            if (existing is null)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<Account>.Fail("AccountNotFound", "Account not found.", 404);
            }

            if (existing.VerificationLevel == VerificationLevel.Verified)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<Account>.Ok(existing);
            }

            await using (var updateCmd = new NpgsqlCommand("""
                UPDATE "Accounts" SET "VerificationLevel" = 'Verified', "UpdatedAtUtc" = @now
                WHERE "Id" = @id;
                """, conn, tx))
            {
                updateCmd.Parameters.AddWithValue("now", nowUtc);
                updateCmd.Parameters.AddWithValue("id", accountId);
                await updateCmd.ExecuteNonQueryAsync(ct);
            }

            var updated = existing with { VerificationLevel = VerificationLevel.Verified, UpdatedAtUtc = nowUtc };
            await InsertAuditCoreAsync(conn, tx, new AuditRecord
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
            }, ct);

            await tx.CommitAsync(ct);
            return OperationResult<Account>.Ok(updated);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<WalletBalance?> GetWalletBalanceAsync(Guid accountId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT w."Id", w."AccountId", w."Currency",
                   COALESCE(SUM(l."AvailableDelta"), 0.00),
                   COALESCE(SUM(l."HeldDelta"), 0.00)
            FROM "Wallets" w
            LEFT JOIN "LedgerEntries" l ON l."WalletId" = w."Id"
            WHERE w."AccountId" = @accountId
            GROUP BY w."Id", w."AccountId", w."Currency";
            """, conn);
        cmd.Parameters.AddWithValue("accountId", accountId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        return new WalletBalance(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetString(2).Trim(),
            reader.GetDecimal(3),
            reader.GetDecimal(4));
    }

    public async Task<PagedResult<LedgerEntry>> GetLedgerHistoryAsync(Guid accountId, int page, int pageSize, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);

        await using var countCmd = new NpgsqlCommand("""
            SELECT COUNT(*)
            FROM "LedgerEntries" l
            JOIN "Wallets" w ON w."Id" = l."WalletId"
            WHERE w."AccountId" = @accountId;
            """, conn);
        countCmd.Parameters.AddWithValue("accountId", accountId);
        var total = Convert.ToInt32(await countCmd.ExecuteScalarAsync(ct));

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 200);

        await using var dataCmd = new NpgsqlCommand("""
            SELECT l."Id", l."WalletId", l."PaymentId", l."InitiatingAgentUserId",
                   l."EntryType", l."AvailableDelta", l."HeldDelta", l."CreatedAtUtc",
                   p."PaymentReference"
            FROM "LedgerEntries" l
            JOIN "Wallets" w ON w."Id" = l."WalletId"
            LEFT JOIN "Payments" p ON p."Id" = l."PaymentId"
            WHERE w."AccountId" = @accountId
            ORDER BY l."CreatedAtUtc" DESC
            LIMIT @limit OFFSET @offset;
            """, conn);
        dataCmd.Parameters.AddWithValue("accountId", accountId);
        dataCmd.Parameters.AddWithValue("limit", safeSize);
        dataCmd.Parameters.AddWithValue("offset", (safePage - 1) * safeSize);

        var items = new List<LedgerEntry>();
        await using var reader = await dataCmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            items.Add(MapLedgerEntry(reader));
        }
        return new PagedResult<LedgerEntry>(items, safePage, safeSize, total);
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
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            var walletLock = await LockAccountAndWalletAsync(conn, tx, accountId, ct);
            if (walletLock is null)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<TopUpResponse>.Fail("AccountNotFound", "Customer account not found.", 404);
            }

            if (await IsAccountBlockedCoreAsync(conn, tx, accountId, walletLock.Value.AccountStatus, nowUtc, ct))
            {
                await tx.RollbackAsync(ct);
                return OperationResult<TopUpResponse>.Fail("AccountBlocked", "Account is blocked; top-ups are not permitted.", 422);
            }

            var entryId = Guid.NewGuid();
            await InsertLedgerEntryCoreAsync(conn, tx, new LedgerEntry
            {
                Id = entryId,
                WalletId = walletLock.Value.WalletId,
                PaymentId = null,
                InitiatingAgentUserId = initiatingAgentUserId,
                EntryType = entryType,
                AvailableDelta = amount,
                HeldDelta = 0.00m,
                CreatedAtUtc = nowUtc
            }, ct);

            await InsertAuditCoreAsync(conn, tx, new AuditRecord
            {
                Id = Guid.NewGuid(),
                LedgerEntryId = entryId,
                ActorUserId = actor.UserId,
                ActorType = actor.ActorType,
                Action = auditAction,
                EntityType = "Wallet",
                EntityId = walletLock.Value.WalletId.ToString(),
                NewValueJson = auditNewValue is null ? null : JsonSerializer.Serialize(auditNewValue),
                Reason = auditReason,
                OccurredAtUtc = nowUtc
            }, ct);

            var balance = await ComputeBalanceCoreAsync(conn, tx, walletLock.Value.WalletId, accountId, walletLock.Value.Currency, ct);
            await tx.CommitAsync(ct);
            return OperationResult<TopUpResponse>.Ok(new TopUpResponse(entryId, walletLock.Value.WalletId, amount, balance, nowUtc));
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<OperationResult<WalletBalance>> HoldFundsAtomicAsync(
        HoldFundsRequest request,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            var walletLock = await LockAccountAndWalletAsync(conn, tx, request.AccountId, ct);
            if (walletLock is null)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<WalletBalance>.Fail("AccountNotFound", "Account or wallet not found.", 404);
            }

            if (await IsAccountBlockedCoreAsync(conn, tx, request.AccountId, walletLock.Value.AccountStatus, nowUtc, ct))
            {
                await tx.RollbackAsync(ct);
                return OperationResult<WalletBalance>.Fail("AccountBlocked", "Account is currently blocked.", 422);
            }

            var current = await ComputeBalanceCoreAsync(conn, tx, walletLock.Value.WalletId, request.AccountId, walletLock.Value.Currency, ct);
            if (current.AvailableBalance < request.Amount)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<WalletBalance>.Fail(
                    "InsufficientFunds",
                    $"Insufficient funds. Available: {current.AvailableBalance:F2} EGP, required: {request.Amount:F2} EGP.",
                    422);
            }

            var entryId = Guid.NewGuid();
            await InsertLedgerEntryCoreAsync(conn, tx, new LedgerEntry
            {
                Id = entryId,
                WalletId = walletLock.Value.WalletId,
                PaymentId = request.PaymentId,
                EntryType = LedgerEntryType.Hold,
                AvailableDelta = -request.Amount,
                HeldDelta = request.Amount,
                CreatedAtUtc = nowUtc
            }, ct);

            await InsertAuditCoreAsync(conn, tx, new AuditRecord
            {
                Id = Guid.NewGuid(),
                LedgerEntryId = entryId,
                ActorUserId = actor.UserId,
                ActorType = actor.ActorType,
                Action = "FundsHeld",
                EntityType = "Payment",
                EntityId = request.PaymentReference,
                NewValueJson = JsonSerializer.Serialize(new { request.Amount, walletLock.Value.WalletId }),
                Reason = $"Hold funds for payment {request.PaymentReference}",
                OccurredAtUtc = nowUtc
            }, ct);

            var updated = new WalletBalance(
                walletLock.Value.WalletId,
                request.AccountId,
                walletLock.Value.Currency,
                current.AvailableBalance - request.Amount,
                current.HeldBalance + request.Amount);

            await tx.CommitAsync(ct);
            return OperationResult<WalletBalance>.Ok(updated);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<OperationResult<WalletBalance>> FinalizeHoldAtomicAsync(
        FinalizeHoldRequest request,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            var customerWallet = await GetWalletInfoAsync(conn, tx, request.CustomerAccountId, ct);
            if (customerWallet is null)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<WalletBalance>.Fail("WalletNotFound", "Customer wallet not found.", 404);
            }

            (Guid WalletId, Guid AccountId, string Currency)? agentWallet = null;
            if (request.InitiatingAgentUserId.HasValue && request.AgentCommissionAmount > 0)
            {
                agentWallet = await GetWalletInfoByUserIdAsync(conn, tx, request.InitiatingAgentUserId.Value, ct);
                if (agentWallet is null)
                {
                    await tx.RollbackAsync(ct);
                    return OperationResult<WalletBalance>.Fail("AgentWalletNotFound", "Initiating agent wallet not found.", 404);
                }
            }

            // Lock wallets in ascending UUID order to avoid deadlocks
            var walletIdsToLock = agentWallet is null || agentWallet.Value.WalletId == customerWallet.Value.WalletId
                ? new[] { customerWallet.Value.WalletId }
                : new[] { customerWallet.Value.WalletId, agentWallet.Value.WalletId }.OrderBy(x => x).ToArray();

            await using (var lockCmd = new NpgsqlCommand("""
                SELECT "Id" FROM "Wallets" WHERE "Id" = ANY(@ids) ORDER BY "Id" FOR UPDATE;
                """, conn, tx))
            {
                lockCmd.Parameters.AddWithValue("ids", walletIdsToLock);
                await lockCmd.ExecuteNonQueryAsync(ct);
            }

            var current = await ComputeBalanceCoreAsync(conn, tx, customerWallet.Value.WalletId, request.CustomerAccountId, customerWallet.Value.Currency, ct);
            var totalToFinalize = request.PrincipalAmount + request.FeeAmount;
            if (current.HeldBalance < totalToFinalize)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<WalletBalance>.Fail("InsufficientHeldBalance", $"Held balance {current.HeldBalance:F2} EGP is less than required {totalToFinalize:F2} EGP.", 409);
            }

            var chargeId = Guid.NewGuid();
            await InsertLedgerEntryCoreAsync(conn, tx, new LedgerEntry
            {
                Id = chargeId,
                WalletId = customerWallet.Value.WalletId,
                PaymentId = request.PaymentId,
                InitiatingAgentUserId = request.InitiatingAgentUserId,
                EntryType = LedgerEntryType.FinalCharge,
                AvailableDelta = 0.00m,
                HeldDelta = -request.PrincipalAmount,
                CreatedAtUtc = nowUtc
            }, ct);
            await InsertAuditCoreAsync(conn, tx, new AuditRecord
            {
                Id = Guid.NewGuid(),
                LedgerEntryId = chargeId,
                ActorUserId = actor.UserId,
                ActorType = actor.ActorType,
                Action = "FinalChargeRecorded",
                EntityType = "Payment",
                EntityId = request.PaymentReference,
                NewValueJson = JsonSerializer.Serialize(new { request.PrincipalAmount }),
                Reason = $"Final charge for payment {request.PaymentReference}",
                OccurredAtUtc = nowUtc
            }, ct);

            if (request.FeeAmount > 0)
            {
                var feeId = Guid.NewGuid();
                await InsertLedgerEntryCoreAsync(conn, tx, new LedgerEntry
                {
                    Id = feeId,
                    WalletId = customerWallet.Value.WalletId,
                    PaymentId = request.PaymentId,
                    InitiatingAgentUserId = request.InitiatingAgentUserId,
                    EntryType = LedgerEntryType.FeeIncome,
                    AvailableDelta = 0.00m,
                    HeldDelta = -request.FeeAmount,
                    CreatedAtUtc = nowUtc
                }, ct);
                await InsertAuditCoreAsync(conn, tx, new AuditRecord
                {
                    Id = Guid.NewGuid(),
                    LedgerEntryId = feeId,
                    ActorUserId = actor.UserId,
                    ActorType = actor.ActorType,
                    Action = "FeeIncomeRecorded",
                    EntityType = "Payment",
                    EntityId = request.PaymentReference,
                    NewValueJson = JsonSerializer.Serialize(new { request.FeeAmount }),
                    Reason = $"Service fee income for payment {request.PaymentReference}",
                    OccurredAtUtc = nowUtc
                }, ct);
            }

            if (agentWallet is not null && request.AgentCommissionAmount > 0)
            {
                var commId = Guid.NewGuid();
                await InsertLedgerEntryCoreAsync(conn, tx, new LedgerEntry
                {
                    Id = commId,
                    WalletId = agentWallet.Value.WalletId,
                    PaymentId = request.PaymentId,
                    InitiatingAgentUserId = request.InitiatingAgentUserId,
                    EntryType = LedgerEntryType.AgentCommission,
                    AvailableDelta = request.AgentCommissionAmount,
                    HeldDelta = 0.00m,
                    CreatedAtUtc = nowUtc
                }, ct);
                await InsertAuditCoreAsync(conn, tx, new AuditRecord
                {
                    Id = Guid.NewGuid(),
                    LedgerEntryId = commId,
                    ActorUserId = request.InitiatingAgentUserId,
                    ActorType = actor.ActorType,
                    Action = "AgentCommissionCredited",
                    EntityType = "Payment",
                    EntityId = request.PaymentReference,
                    NewValueJson = JsonSerializer.Serialize(new { request.AgentCommissionAmount, agentWallet.Value.WalletId }),
                    Reason = $"Agent commission for completed payment {request.PaymentReference}",
                    OccurredAtUtc = nowUtc
                }, ct);
            }

            var updated = await ComputeBalanceCoreAsync(conn, tx, customerWallet.Value.WalletId, request.CustomerAccountId, customerWallet.Value.Currency, ct);
            await tx.CommitAsync(ct);
            return OperationResult<WalletBalance>.Ok(updated);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<OperationResult<WalletBalance>> ReleaseHoldAtomicAsync(
        ReleaseHoldRequest request,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            var walletLock = await LockAccountAndWalletAsync(conn, tx, request.CustomerAccountId, ct);
            if (walletLock is null)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<WalletBalance>.Fail("WalletNotFound", "Customer wallet not found.", 404);
            }

            var current = await ComputeBalanceCoreAsync(conn, tx, walletLock.Value.WalletId, request.CustomerAccountId, walletLock.Value.Currency, ct);
            if (current.HeldBalance < request.TotalHeldAmount)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<WalletBalance>.Fail("InsufficientHeldBalance", $"Held balance {current.HeldBalance:F2} EGP is less than release amount {request.TotalHeldAmount:F2} EGP.", 409);
            }

            var entryId = Guid.NewGuid();
            await InsertLedgerEntryCoreAsync(conn, tx, new LedgerEntry
            {
                Id = entryId,
                WalletId = walletLock.Value.WalletId,
                PaymentId = request.PaymentId,
                EntryType = LedgerEntryType.ReleaseHold,
                AvailableDelta = request.TotalHeldAmount,
                HeldDelta = -request.TotalHeldAmount,
                CreatedAtUtc = nowUtc
            }, ct);
            await InsertAuditCoreAsync(conn, tx, new AuditRecord
            {
                Id = Guid.NewGuid(),
                LedgerEntryId = entryId,
                ActorUserId = actor.UserId,
                ActorType = actor.ActorType,
                Action = "HoldReleased",
                EntityType = "Payment",
                EntityId = request.PaymentReference,
                NewValueJson = JsonSerializer.Serialize(new { ReleasedAmount = request.TotalHeldAmount }),
                Reason = request.Reason,
                OccurredAtUtc = nowUtc
            }, ct);

            var updated = new WalletBalance(
                walletLock.Value.WalletId,
                request.CustomerAccountId,
                walletLock.Value.Currency,
                current.AvailableBalance + request.TotalHeldAmount,
                current.HeldBalance - request.TotalHeldAmount);

            await tx.CommitAsync(ct);
            return OperationResult<WalletBalance>.Ok(updated);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<OperationResult<WalletBalance>> RefundCompletedPaymentAtomicAsync(
        RefundPaymentRequest request,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            var walletLock = await LockAccountAndWalletAsync(conn, tx, request.CustomerAccountId, ct);
            if (walletLock is null)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<WalletBalance>.Fail("WalletNotFound", "Customer wallet not found.", 404);
            }

            var entryId = Guid.NewGuid();
            await InsertLedgerEntryCoreAsync(conn, tx, new LedgerEntry
            {
                Id = entryId,
                WalletId = walletLock.Value.WalletId,
                PaymentId = request.PaymentId,
                EntryType = LedgerEntryType.Refund,
                AvailableDelta = request.Amount,
                HeldDelta = 0.00m,
                CreatedAtUtc = nowUtc
            }, ct);
            await InsertAuditCoreAsync(conn, tx, new AuditRecord
            {
                Id = Guid.NewGuid(),
                LedgerEntryId = entryId,
                ActorUserId = actor.UserId,
                ActorType = actor.ActorType,
                Action = "CompletedPaymentRefunded",
                EntityType = "Payment",
                EntityId = request.PaymentReference,
                NewValueJson = JsonSerializer.Serialize(new { RefundedAmount = request.Amount }),
                Reason = request.Reason,
                OccurredAtUtc = nowUtc
            }, ct);

            var updated = await ComputeBalanceCoreAsync(conn, tx, walletLock.Value.WalletId, request.CustomerAccountId, walletLock.Value.Currency, ct);
            await tx.CommitAsync(ct);
            return OperationResult<WalletBalance>.Ok(updated);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<IReadOnlyList<Biller>> GetBillersAsync(bool includeInactive, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);

        var billers = new Dictionary<Guid, Biller>();
        var servicesByBiller = new Dictionary<Guid, List<BillerServiceItem>>();

        await using (var bCmd = new NpgsqlCommand("""
            SELECT "Id", "Code", "Name", "ProtocolType", "IsActive", "CreatedAtUtc"
            FROM "Billers"
            WHERE (@includeInactive = TRUE OR "IsActive" = TRUE)
            ORDER BY "Name";
            """, conn))
        {
            bCmd.Parameters.AddWithValue("includeInactive", includeInactive);
            await using var reader = await bCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var id = reader.GetGuid(0);
                billers[id] = new Biller
                {
                    Id = id,
                    Code = reader.GetString(1),
                    Name = reader.GetString(2),
                    ProtocolType = reader.GetString(3),
                    IsActive = reader.GetBoolean(4),
                    CreatedAtUtc = reader.GetDateTime(5)
                };
                servicesByBiller[id] = [];
            }
        }

        if (billers.Count == 0)
        {
            return [];
        }

        await using (var sCmd = new NpgsqlCommand("""
            SELECT "Id", "BillerId", "Name", "ServiceType", "RequiredFieldsSchema"::text, "MinAmount", "MaxAmount", "IsActive"
            FROM "Services"
            WHERE (@includeInactive = TRUE OR "IsActive" = TRUE)
            ORDER BY "Name";
            """, conn))
        {
            sCmd.Parameters.AddWithValue("includeInactive", includeInactive);
            await using var reader = await sCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var billerId = reader.GetGuid(1);
                if (servicesByBiller.TryGetValue(billerId, out var list))
                {
                    list.Add(MapService(reader));
                }
            }
        }

        return billers.Values.Select(b => b with { Services = servicesByBiller[b.Id] }).ToList();
    }

    public async Task<Biller?> GetBillerByIdAsync(Guid billerId, CancellationToken ct = default)
    {
        var all = await GetBillersAsync(includeInactive: true, ct);
        return all.FirstOrDefault(b => b.Id == billerId);
    }

    public async Task<Biller?> GetBillerByCodeAsync(string code, CancellationToken ct = default)
    {
        var all = await GetBillersAsync(includeInactive: true, ct);
        return all.FirstOrDefault(b => string.Equals(b.Code, code, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<OperationResult<Biller>> CreateBillerAsync(Biller biller, AuditRecord audit, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO "Billers" ("Id", "Code", "Name", "ProtocolType", "IsActive", "CreatedAtUtc")
                VALUES (@id, @code, @name, @protocol, @isActive, @createdAt);
                """, conn, tx))
            {
                cmd.Parameters.AddWithValue("id", biller.Id);
                cmd.Parameters.AddWithValue("code", biller.Code);
                cmd.Parameters.AddWithValue("name", biller.Name);
                cmd.Parameters.AddWithValue("protocol", biller.ProtocolType);
                cmd.Parameters.AddWithValue("isActive", biller.IsActive);
                cmd.Parameters.AddWithValue("createdAt", biller.CreatedAtUtc);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await InsertAuditCoreAsync(conn, tx, audit, ct);
            await tx.CommitAsync(ct);
            return OperationResult<Biller>.Ok(biller, 201);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await tx.RollbackAsync(ct);
            return OperationResult<Biller>.Fail("DuplicateBillerCode", $"Biller code '{biller.Code}' already exists.", 409);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<OperationResult<Biller>> UpdateBillerAsync(Biller biller, AuditRecord audit, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await using var cmd = new NpgsqlCommand("""
                UPDATE "Billers" SET "Name" = @name, "ProtocolType" = @protocol, "IsActive" = @isActive
                WHERE "Id" = @id;
                """, conn, tx);
            cmd.Parameters.AddWithValue("id", biller.Id);
            cmd.Parameters.AddWithValue("name", biller.Name);
            cmd.Parameters.AddWithValue("protocol", biller.ProtocolType);
            cmd.Parameters.AddWithValue("isActive", biller.IsActive);
            var rows = await cmd.ExecuteNonQueryAsync(ct);
            if (rows == 0)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<Biller>.Fail("BillerNotFound", "Biller not found.", 404);
            }
            await InsertAuditCoreAsync(conn, tx, audit, ct);
            await tx.CommitAsync(ct);
            return OperationResult<Biller>.Ok(biller);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<BillerServiceItem?> GetServiceByIdAsync(Guid serviceId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT "Id", "BillerId", "Name", "ServiceType", "RequiredFieldsSchema"::text, "MinAmount", "MaxAmount", "IsActive"
            FROM "Services" WHERE "Id" = @id;
            """, conn);
        cmd.Parameters.AddWithValue("id", serviceId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? MapService(reader) : null;
    }

    public async Task<OperationResult<BillerServiceItem>> CreateServiceAsync(BillerServiceItem service, AuditRecord audit, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO "Services" ("Id", "BillerId", "Name", "ServiceType", "RequiredFieldsSchema", "MinAmount", "MaxAmount", "IsActive")
                VALUES (@id, @billerId, @name, @serviceType, @schema::jsonb, @minAmount, @maxAmount, @isActive);
                """, conn, tx);
            cmd.Parameters.AddWithValue("id", service.Id);
            cmd.Parameters.AddWithValue("billerId", service.BillerId);
            cmd.Parameters.AddWithValue("name", service.Name);
            cmd.Parameters.AddWithValue("serviceType", service.ServiceType);
            cmd.Parameters.AddWithValue("schema", service.RequiredFieldsSchema);
            cmd.Parameters.AddWithValue("minAmount", service.MinAmount);
            cmd.Parameters.AddWithValue("maxAmount", service.MaxAmount);
            cmd.Parameters.AddWithValue("isActive", service.IsActive);
            await cmd.ExecuteNonQueryAsync(ct);

            await InsertAuditCoreAsync(conn, tx, audit, ct);
            await tx.CommitAsync(ct);
            return OperationResult<BillerServiceItem>.Ok(service, 201);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            await tx.RollbackAsync(ct);
            return OperationResult<BillerServiceItem>.Fail("BillerNotFound", "Biller not found.", 404);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<OperationResult<BillerServiceItem>> UpdateServiceAsync(BillerServiceItem service, AuditRecord audit, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await using var cmd = new NpgsqlCommand("""
                UPDATE "Services"
                SET "Name" = @name, "ServiceType" = @serviceType, "RequiredFieldsSchema" = @schema::jsonb,
                    "MinAmount" = @minAmount, "MaxAmount" = @maxAmount, "IsActive" = @isActive
                WHERE "Id" = @id;
                """, conn, tx);
            cmd.Parameters.AddWithValue("id", service.Id);
            cmd.Parameters.AddWithValue("name", service.Name);
            cmd.Parameters.AddWithValue("serviceType", service.ServiceType);
            cmd.Parameters.AddWithValue("schema", service.RequiredFieldsSchema);
            cmd.Parameters.AddWithValue("minAmount", service.MinAmount);
            cmd.Parameters.AddWithValue("maxAmount", service.MaxAmount);
            cmd.Parameters.AddWithValue("isActive", service.IsActive);
            var rows = await cmd.ExecuteNonQueryAsync(ct);
            if (rows == 0)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<BillerServiceItem>.Fail("ServiceNotFound", "Service not found.", 404);
            }

            await InsertAuditCoreAsync(conn, tx, audit, ct);
            await tx.CommitAsync(ct);
            return OperationResult<BillerServiceItem>.Ok(service);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<IReadOnlyList<PaymentLimit>> GetPaymentLimitsAsync(CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT "Id", "VerificationLevel", "MinPaymentAmount", "MaxPaymentAmount", "DailyLimitAmount", "Version"
            FROM "PaymentLimits" ORDER BY "DailyLimitAmount";
            """, conn);
        var list = new List<PaymentLimit>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new PaymentLimit
            {
                Id = reader.GetGuid(0),
                VerificationLevel = reader.GetString(1),
                MinPaymentAmount = reader.GetDecimal(2),
                MaxPaymentAmount = reader.GetDecimal(3),
                DailyLimitAmount = reader.GetDecimal(4),
                Version = reader.GetInt32(5)
            });
        }
        return list;
    }

    public async Task<PaymentLimit?> GetPaymentLimitByLevelAsync(string verificationLevel, CancellationToken ct = default)
    {
        var limits = await GetPaymentLimitsAsync(ct);
        return limits.FirstOrDefault(l => string.Equals(l.VerificationLevel, verificationLevel, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<OperationResult<PaymentLimit>> UpdatePaymentLimitAsync(
        string verificationLevel,
        decimal minAmount,
        decimal maxAmount,
        decimal dailyLimitAmount,
        int expectedVersion,
        AuditRecord audit,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            var limits = new Dictionary<string, PaymentLimit>(StringComparer.OrdinalIgnoreCase);
            await using (var sel = new NpgsqlCommand("""
                SELECT "Id", "VerificationLevel", "MinPaymentAmount", "MaxPaymentAmount", "DailyLimitAmount", "Version"
                FROM "PaymentLimits" FOR UPDATE;
                """, conn, tx))
            await using (var reader = await sel.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    var item = new PaymentLimit
                    {
                        Id = reader.GetGuid(0),
                        VerificationLevel = reader.GetString(1),
                        MinPaymentAmount = reader.GetDecimal(2),
                        MaxPaymentAmount = reader.GetDecimal(3),
                        DailyLimitAmount = reader.GetDecimal(4),
                        Version = reader.GetInt32(5)
                    };
                    limits[item.VerificationLevel] = item;
                }
            }

            if (!limits.TryGetValue(verificationLevel, out var current))
            {
                await tx.RollbackAsync(ct);
                return OperationResult<PaymentLimit>.Fail("LimitNotFound", $"Payment limit '{verificationLevel}' not found.", 404);
            }
            if (current.Version != expectedVersion)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<PaymentLimit>.Fail("ConcurrencyConflict", $"Limit version mismatch: expected {expectedVersion}, current is {current.Version}.", 409);
            }
            if (string.Equals(verificationLevel, "Basic", StringComparison.OrdinalIgnoreCase)
                && limits.TryGetValue("Verified", out var verified)
                && dailyLimitAmount > verified.DailyLimitAmount)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<PaymentLimit>.Fail("InvalidLimit", "Basic daily limit cannot exceed Verified daily limit.", 400);
            }
            if (string.Equals(verificationLevel, "Verified", StringComparison.OrdinalIgnoreCase)
                && limits.TryGetValue("Basic", out var basic)
                && dailyLimitAmount < basic.DailyLimitAmount)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<PaymentLimit>.Fail("InvalidLimit", "Verified daily limit cannot be lower than Basic daily limit.", 400);
            }

            var updated = current with
            {
                MinPaymentAmount = minAmount,
                MaxPaymentAmount = maxAmount,
                DailyLimitAmount = dailyLimitAmount,
                Version = current.Version + 1
            };

            await using (var upd = new NpgsqlCommand("""
                UPDATE "PaymentLimits"
                SET "MinPaymentAmount" = @min, "MaxPaymentAmount" = @max, "DailyLimitAmount" = @daily, "Version" = @newVer
                WHERE "Id" = @id AND "Version" = @expectedVer;
                """, conn, tx))
            {
                upd.Parameters.AddWithValue("min", minAmount);
                upd.Parameters.AddWithValue("max", maxAmount);
                upd.Parameters.AddWithValue("daily", dailyLimitAmount);
                upd.Parameters.AddWithValue("newVer", updated.Version);
                upd.Parameters.AddWithValue("id", current.Id);
                upd.Parameters.AddWithValue("expectedVer", expectedVersion);
                await upd.ExecuteNonQueryAsync(ct);
            }

            await InsertAuditCoreAsync(conn, tx, audit, ct);
            await tx.CommitAsync(ct);
            return OperationResult<PaymentLimit>.Ok(updated);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<FeeRule?> GetActiveFeeRuleAsync(Guid serviceId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT "Id", "ServiceId", "CalculationType", "FixedAmount", "PercentageRate", "MinFeeAmount",
                   "TierThreshold", "TierLowFee", "TierHighFee", "Version", "EffectiveFromUtc", "EffectiveToUtc", "UpdatedAtUtc"
            FROM "FeeRules"
            WHERE "ServiceId" = @serviceId AND "EffectiveToUtc" IS NULL;
            """, conn);
        cmd.Parameters.AddWithValue("serviceId", serviceId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? MapFeeRule(reader) : null;
    }

    public async Task<OperationResult<FeeRule>> UpdateFeeRuleAsync(
        Guid serviceId,
        UpdateFeeRuleRequest request,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            FeeRule? current = null;
            await using (var sel = new NpgsqlCommand("""
                SELECT "Id", "ServiceId", "CalculationType", "FixedAmount", "PercentageRate", "MinFeeAmount",
                       "TierThreshold", "TierLowFee", "TierHighFee", "Version", "EffectiveFromUtc", "EffectiveToUtc", "UpdatedAtUtc"
                FROM "FeeRules"
                WHERE "ServiceId" = @serviceId AND "EffectiveToUtc" IS NULL
                FOR UPDATE;
                """, conn, tx))
            {
                sel.Parameters.AddWithValue("serviceId", serviceId);
                await using var reader = await sel.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    current = MapFeeRule(reader);
                }
            }

            if (current is null)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<FeeRule>.Fail("FeeRuleNotFound", "Active fee rule not found for service.", 404);
            }

            if (current.Version != request.ExpectedVersion)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<FeeRule>.Fail("ConcurrencyConflict", $"Fee rule version mismatch: expected {request.ExpectedVersion}, current is {current.Version}.", 409);
            }

            await using (var closeCmd = new NpgsqlCommand("""
                UPDATE "FeeRules" SET "EffectiveToUtc" = @now, "UpdatedAtUtc" = @now WHERE "Id" = @id;
                """, conn, tx))
            {
                closeCmd.Parameters.AddWithValue("now", nowUtc);
                closeCmd.Parameters.AddWithValue("id", current.Id);
                await closeCmd.ExecuteNonQueryAsync(ct);
            }

            var newRule = new FeeRule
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

            await using (var insCmd = new NpgsqlCommand("""
                INSERT INTO "FeeRules" ("Id", "ServiceId", "CalculationType", "FixedAmount", "PercentageRate", "MinFeeAmount",
                                        "TierThreshold", "TierLowFee", "TierHighFee", "Version", "EffectiveFromUtc", "EffectiveToUtc", "UpdatedAtUtc")
                VALUES (@id, @serviceId, @calcType, @fixed, @pct, @minFee, @tierThresh, @tierLow, @tierHigh, @ver, @effFrom, NULL, @updatedAt);
                """, conn, tx))
            {
                insCmd.Parameters.AddWithValue("id", newRule.Id);
                insCmd.Parameters.AddWithValue("serviceId", newRule.ServiceId);
                insCmd.Parameters.AddWithValue("calcType", newRule.CalculationType);
                insCmd.Parameters.AddWithValue("fixed", (object?)newRule.FixedAmount ?? DBNull.Value);
                insCmd.Parameters.AddWithValue("pct", (object?)newRule.PercentageRate ?? DBNull.Value);
                insCmd.Parameters.AddWithValue("minFee", (object?)newRule.MinFeeAmount ?? DBNull.Value);
                insCmd.Parameters.AddWithValue("tierThresh", (object?)newRule.TierThreshold ?? DBNull.Value);
                insCmd.Parameters.AddWithValue("tierLow", (object?)newRule.TierLowFee ?? DBNull.Value);
                insCmd.Parameters.AddWithValue("tierHigh", (object?)newRule.TierHighFee ?? DBNull.Value);
                insCmd.Parameters.AddWithValue("ver", newRule.Version);
                insCmd.Parameters.AddWithValue("effFrom", newRule.EffectiveFromUtc);
                insCmd.Parameters.AddWithValue("updatedAt", newRule.UpdatedAtUtc);
                await insCmd.ExecuteNonQueryAsync(ct);
            }

            await InsertAuditCoreAsync(conn, tx, new AuditRecord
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
            }, ct);

            await tx.CommitAsync(ct);
            return OperationResult<FeeRule>.Ok(newRule);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<Promotion> CreatePromotionAsync(Promotion promotion, AuditRecord audit, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO "Promotions" ("Id", "BillerId", "Name", "StartDateUtc", "EndDateUtc", "IsActive")
                VALUES (@id, @billerId, @name, @start, @end, @isActive);
                """, conn, tx);
            cmd.Parameters.AddWithValue("id", promotion.Id);
            cmd.Parameters.AddWithValue("billerId", promotion.BillerId);
            cmd.Parameters.AddWithValue("name", promotion.Name);
            cmd.Parameters.AddWithValue("start", promotion.StartDateUtc);
            cmd.Parameters.AddWithValue("end", promotion.EndDateUtc);
            cmd.Parameters.AddWithValue("isActive", promotion.IsActive);
            await cmd.ExecuteNonQueryAsync(ct);

            await InsertAuditCoreAsync(conn, tx, audit, ct);
            await tx.CommitAsync(ct);
            return promotion;
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<SystemConfigurationItem?> GetSystemConfigAsync(string configKey, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT "ConfigKey", "ConfigValue", "Description", "Version", "UpdatedAtUtc"
            FROM "SystemConfigurations" WHERE "ConfigKey" = @key;
            """, conn);
        cmd.Parameters.AddWithValue("key", configKey);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }
        return new SystemConfigurationItem
        {
            ConfigKey = reader.GetString(0),
            ConfigValue = reader.GetString(1),
            Description = reader.GetString(2),
            Version = reader.GetInt32(3),
            UpdatedAtUtc = reader.GetDateTime(4)
        };
    }

    public async Task<OperationResult<SystemConfigurationItem>> UpdateSystemConfigAsync(
        string configKey,
        string configValue,
        int expectedVersion,
        AuditRecord audit,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            SystemConfigurationItem? current = null;
            await using (var sel = new NpgsqlCommand("""
                SELECT "ConfigKey", "ConfigValue", "Description", "Version", "UpdatedAtUtc"
                FROM "SystemConfigurations" WHERE "ConfigKey" = @key FOR UPDATE;
                """, conn, tx))
            {
                sel.Parameters.AddWithValue("key", configKey);
                await using var reader = await sel.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    current = new SystemConfigurationItem
                    {
                        ConfigKey = reader.GetString(0),
                        ConfigValue = reader.GetString(1),
                        Description = reader.GetString(2),
                        Version = reader.GetInt32(3),
                        UpdatedAtUtc = reader.GetDateTime(4)
                    };
                }
            }

            if (current is null)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<SystemConfigurationItem>.Fail("ConfigNotFound", $"Configuration key '{configKey}' not found.", 404);
            }
            if (current.Version != expectedVersion)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<SystemConfigurationItem>.Fail("ConcurrencyConflict", $"Config version mismatch: expected {expectedVersion}, current is {current.Version}.", 409);
            }

            var updated = current with { ConfigValue = configValue, Version = current.Version + 1, UpdatedAtUtc = nowUtc };
            await using (var upd = new NpgsqlCommand("""
                UPDATE "SystemConfigurations"
                SET "ConfigValue" = @val, "Version" = @ver, "UpdatedAtUtc" = @now
                WHERE "ConfigKey" = @key;
                """, conn, tx))
            {
                upd.Parameters.AddWithValue("val", configValue);
                upd.Parameters.AddWithValue("ver", updated.Version);
                upd.Parameters.AddWithValue("now", nowUtc);
                upd.Parameters.AddWithValue("key", configKey);
                await upd.ExecuteNonQueryAsync(ct);
            }

            await InsertAuditCoreAsync(conn, tx, audit, ct);
            await tx.CommitAsync(ct);
            return OperationResult<SystemConfigurationItem>.Ok(updated);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<PaymentSearchResponse?> SearchPaymentByReferenceAsync(string reference, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);

        PaymentSummaryRecord? payment = null;
        await using (var pCmd = new NpgsqlCommand("""
            SELECT p."Id", p."PaymentReference", p."BillerReference", p."CustomerAccountId", p."InitiatingAgentAccountId",
                   p."ServiceId", b."Code", b."Name", s."Name", p."CustomerIdentifierMasked",
                   p."PrincipalAmount", p."FeeAmount", p."TotalAmount", p."AgentCommissionAmount",
                   p."State", p."FailureReason", p."IsReconciliationFlagged", p."ReconciliationNote",
                   p."CreatedAtUtc", p."UpdatedAtUtc"
            FROM "Payments" p
            JOIN "Services" s ON s."Id" = p."ServiceId"
            JOIN "Billers" b ON b."Id" = s."BillerId"
            WHERE p."PaymentReference" = @ref OR p."BillerReference" = @ref
            LIMIT 1;
            """, conn))
        {
            pCmd.Parameters.AddWithValue("ref", reference);
            await using var reader = await pCmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                payment = new PaymentSummaryRecord
                {
                    Id = reader.GetGuid(0),
                    PaymentReference = reader.GetString(1),
                    BillerReference = reader.IsDBNull(2) ? null : reader.GetString(2),
                    CustomerAccountId = reader.GetGuid(3),
                    InitiatingAgentAccountId = reader.IsDBNull(4) ? null : reader.GetGuid(4),
                    ServiceId = reader.GetGuid(5),
                    BillerCode = reader.GetString(6),
                    BillerName = reader.GetString(7),
                    ServiceName = reader.GetString(8),
                    CustomerIdentifierMasked = reader.GetString(9),
                    PrincipalAmount = reader.GetDecimal(10),
                    FeeAmount = reader.GetDecimal(11),
                    TotalAmount = reader.GetDecimal(12),
                    AgentCommissionAmount = reader.GetDecimal(13),
                    State = reader.GetString(14),
                    FailureReason = reader.IsDBNull(15) ? null : reader.GetString(15),
                    IsReconciliationFlagged = reader.GetBoolean(16),
                    ReconciliationNote = reader.IsDBNull(17) ? null : reader.GetString(17),
                    CreatedAtUtc = reader.GetDateTime(18),
                    UpdatedAtUtc = reader.GetDateTime(19)
                };
            }
        }

        if (payment is null)
        {
            return null;
        }

        var transitions = new List<PaymentStateTransitionDto>();
        await using (var tCmd = new NpgsqlCommand("""
            SELECT "Id", "FromState", "ToState", "Reason", "TransitionedAtUtc"
            FROM "PaymentStateTransitions" WHERE "PaymentId" = @pid ORDER BY "TransitionedAtUtc";
            """, conn))
        {
            tCmd.Parameters.AddWithValue("pid", payment.Id);
            await using var reader = await tCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                transitions.Add(new PaymentStateTransitionDto(
                    reader.GetGuid(0),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetDateTime(4)));
            }
        }

        var ledger = new List<LedgerEntry>();
        await using (var lCmd = new NpgsqlCommand("""
            SELECT "Id", "WalletId", "PaymentId", "InitiatingAgentUserId",
                   "EntryType", "AvailableDelta", "HeldDelta", "CreatedAtUtc", @payRef
            FROM "LedgerEntries" WHERE "PaymentId" = @pid ORDER BY "CreatedAtUtc";
            """, conn))
        {
            lCmd.Parameters.AddWithValue("pid", payment.Id);
            lCmd.Parameters.AddWithValue("payRef", payment.PaymentReference);
            await using var reader = await lCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                ledger.Add(MapLedgerEntry(reader));
            }
        }

        var attempts = new List<PaymentAttemptDto>();
        await using (var aCmd = new NpgsqlCommand("""
            SELECT "Id", "AttemptNumber", "AttemptType", "RequestPayload", "ResponsePayload",
                   "Outcome", "IsDuplicateCallback", "AttemptedAtUtc"
            FROM "PaymentAttempts" WHERE "PaymentId" = @pid ORDER BY "AttemptedAtUtc";
            """, conn))
        {
            aCmd.Parameters.AddWithValue("pid", payment.Id);
            await using var reader = await aCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                attempts.Add(new PaymentAttemptDto(
                    reader.GetGuid(0),
                    reader.GetInt32(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetString(5),
                    reader.GetBoolean(6),
                    reader.GetDateTime(7)));
            }
        }

        var notifRows = new List<(Guid Id, string Channel, string EventType, string Status, int AttemptCount, DateTime CreatedAtUtc)>();
        await using (var nCmd = new NpgsqlCommand("""
            SELECT "Id", "Channel", "EventType", "Status", "AttemptCount", "CreatedAtUtc"
            FROM "Notifications" WHERE "PaymentId" = @pid ORDER BY "CreatedAtUtc";
            """, conn))
        {
            nCmd.Parameters.AddWithValue("pid", payment.Id);
            await using var reader = await nCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                notifRows.Add((
                    reader.GetGuid(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetInt32(4),
                    reader.GetDateTime(5)));
            }
        }

        var notifications = new List<PaymentNotificationDto>();
        foreach (var n in notifRows)
        {
            var naList = new List<NotificationAttemptDto>();
            await using var naCmd = new NpgsqlCommand("""
                SELECT "AttemptNumber", "IsSuccess", "IsPermanentError", "ErrorMessage", "AttemptedAtUtc"
                FROM "NotificationAttempts" WHERE "NotificationId" = @nid ORDER BY "AttemptNumber";
                """, conn);
            naCmd.Parameters.AddWithValue("nid", n.Id);
            await using var naReader = await naCmd.ExecuteReaderAsync(ct);
            while (await naReader.ReadAsync(ct))
            {
                naList.Add(new NotificationAttemptDto(
                    naReader.GetInt32(0),
                    naReader.GetBoolean(1),
                    naReader.GetBoolean(2),
                    naReader.IsDBNull(3) ? null : naReader.GetString(3),
                    naReader.GetDateTime(4)));
            }
            notifications.Add(new PaymentNotificationDto(n.Id, n.Channel, n.EventType, n.Status, n.AttemptCount, n.CreatedAtUtc, naList));
        }

        return new PaymentSearchResponse(payment, transitions, ledger, attempts, notifications);
    }

    public async Task<OperationResult<AccountBlockActionResponse>> BlockAccountAtomicAsync(
        Guid accountId,
        string reason,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            var walletLock = await LockAccountAndWalletAsync(conn, tx, accountId, ct);
            if (walletLock is null)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<AccountBlockActionResponse>.Fail("AccountNotFound", "Account not found.", 404);
            }

            if (walletLock.Value.AccountStatus == AccountStatus.Blocked)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<AccountBlockActionResponse>.Fail("AlreadyBlocked", "Account is already blocked.", 409);
            }

            var blockId = Guid.NewGuid();
            await using (var blkCmd = new NpgsqlCommand("""
                INSERT INTO "AccountBlocks" ("Id", "AccountId", "BlockType", "Reason", "BlockedByUserId", "BlockedAtUtc")
                VALUES (@id, @accountId, 'SupportManual', @reason, @actorId, @now);
                """, conn, tx))
            {
                blkCmd.Parameters.AddWithValue("id", blockId);
                blkCmd.Parameters.AddWithValue("accountId", accountId);
                blkCmd.Parameters.AddWithValue("reason", reason);
                blkCmd.Parameters.AddWithValue("actorId", (object?)actor.UserId ?? DBNull.Value);
                blkCmd.Parameters.AddWithValue("now", nowUtc);
                await blkCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var updCmd = new NpgsqlCommand("""
                UPDATE "Accounts" SET "Status" = 'Blocked', "UpdatedAtUtc" = @now WHERE "Id" = @accountId;
                """, conn, tx))
            {
                updCmd.Parameters.AddWithValue("now", nowUtc);
                updCmd.Parameters.AddWithValue("accountId", accountId);
                await updCmd.ExecuteNonQueryAsync(ct);
            }

            await InsertAuditCoreAsync(conn, tx, new AuditRecord
            {
                Id = Guid.NewGuid(),
                ActorUserId = actor.UserId,
                ActorType = actor.ActorType,
                Action = "AccountBlocked",
                EntityType = "Account",
                EntityId = accountId.ToString(),
                OldValueJson = JsonSerializer.Serialize(new { Status = walletLock.Value.AccountStatus.ToString() }),
                NewValueJson = JsonSerializer.Serialize(new { Status = "Blocked", Id = blockId }),
                Reason = reason,
                OccurredAtUtc = nowUtc
            }, ct);

            await tx.CommitAsync(ct);
            return OperationResult<AccountBlockActionResponse>.Ok(new AccountBlockActionResponse(accountId, AccountStatus.Blocked, blockId, "Account blocked successfully.", nowUtc));
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<OperationResult<AccountBlockActionResponse>> UnblockAccountAtomicAsync(
        Guid accountId,
        string reason,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            var walletLock = await LockAccountAndWalletAsync(conn, tx, accountId, ct);
            if (walletLock is null)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<AccountBlockActionResponse>.Fail("AccountNotFound", "Account not found.", 404);
            }

            var hasActiveBlock = walletLock.Value.AccountStatus == AccountStatus.Blocked ||
                                 await IsAccountBlockedCoreAsync(conn, tx, accountId, walletLock.Value.AccountStatus, nowUtc, ct);
            if (!hasActiveBlock)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<AccountBlockActionResponse>.Fail("AlreadyActive", "Account is already active with no active blocks.", 409);
            }

            await using (var closeBlocks = new NpgsqlCommand("""
                UPDATE "AccountBlocks"
                SET "UnblockedAtUtc" = @now, "UnblockedByUserId" = @actorId
                WHERE "AccountId" = @accountId AND "UnblockedAtUtc" IS NULL;
                """, conn, tx))
            {
                closeBlocks.Parameters.AddWithValue("now", nowUtc);
                closeBlocks.Parameters.AddWithValue("actorId", (object?)actor.UserId ?? DBNull.Value);
                closeBlocks.Parameters.AddWithValue("accountId", accountId);
                await closeBlocks.ExecuteNonQueryAsync(ct);
            }

            await using (var updAcc = new NpgsqlCommand("""
                UPDATE "Accounts" SET "Status" = 'Active', "UpdatedAtUtc" = @now WHERE "Id" = @accountId;
                """, conn, tx))
            {
                updAcc.Parameters.AddWithValue("now", nowUtc);
                updAcc.Parameters.AddWithValue("accountId", accountId);
                await updAcc.ExecuteNonQueryAsync(ct);
            }

            await InsertAuditCoreAsync(conn, tx, new AuditRecord
            {
                Id = Guid.NewGuid(),
                ActorUserId = actor.UserId,
                ActorType = actor.ActorType,
                Action = "AccountUnblocked",
                EntityType = "Account",
                EntityId = accountId.ToString(),
                OldValueJson = JsonSerializer.Serialize(new { Status = walletLock.Value.AccountStatus.ToString() }),
                NewValueJson = JsonSerializer.Serialize(new { Status = "Active" }),
                Reason = reason,
                OccurredAtUtc = nowUtc
            }, ct);

            await tx.CommitAsync(ct);
            return OperationResult<AccountBlockActionResponse>.Ok(new AccountBlockActionResponse(accountId, AccountStatus.Active, null, "Account unblocked and any velocity blocks cleared.", nowUtc));
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<IReadOnlyList<AccountBlock>> GetAccountBlocksAsync(Guid accountId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT "Id", "AccountId", "BlockType", "Reason", "BlockedByUserId", "BlockedAtUtc",
                   "ExpiresAtUtc", "UnblockedAtUtc", "UnblockedByUserId"
            FROM "AccountBlocks"
            WHERE "AccountId" = @accountId
            ORDER BY "BlockedAtUtc" DESC;
            """, conn);
        cmd.Parameters.AddWithValue("accountId", accountId);
        var list = new List<AccountBlock>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new AccountBlock
            {
                Id = reader.GetGuid(0),
                AccountId = reader.GetGuid(1),
                BlockType = Enum.Parse<BlockType>(reader.GetString(2)),
                Reason = reader.GetString(3),
                BlockedByUserId = reader.IsDBNull(4) ? null : reader.GetGuid(4),
                BlockedAtUtc = reader.GetDateTime(5),
                ExpiresAtUtc = reader.IsDBNull(6) ? null : reader.GetDateTime(6),
                UnblockedAtUtc = reader.IsDBNull(7) ? null : reader.GetDateTime(7),
                UnblockedByUserId = reader.IsDBNull(8) ? null : reader.GetGuid(8)
            });
        }
        return list;
    }

    public async Task<OperationResult<ApproveRefundResponse>> ApproveCompletedPaymentRefundAtomicAsync(
        string paymentReference,
        string reason,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            Guid paymentId = Guid.Empty;
            Guid customerAccountId = Guid.Empty;
            decimal totalAmount = 0.00m;
            string? state = null;

            await using (var sel = new NpgsqlCommand("""
                SELECT "Id", COALESCE("InitiatingAgentAccountId", "CustomerAccountId"), "TotalAmount", "State"
                FROM "Payments"
                WHERE "PaymentReference" = @ref
                FOR UPDATE;
                """, conn, tx))
            {
                sel.Parameters.AddWithValue("ref", paymentReference);
                await using var reader = await sel.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    paymentId = reader.GetGuid(0);
                    customerAccountId = reader.GetGuid(1);
                    totalAmount = reader.GetDecimal(2);
                    state = reader.GetString(3);
                }
            }

            if (state is null)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<ApproveRefundResponse>.Fail("PaymentNotFound", $"Payment '{paymentReference}' not found.", 404);
            }
            if (!string.Equals(state, "Completed", StringComparison.OrdinalIgnoreCase))
            {
                await tx.RollbackAsync(ct);
                return OperationResult<ApproveRefundResponse>.Fail("InvalidStateForRefund", $"Only Completed payments can be refunded via support approval. Current state: '{state}'.", 409);
            }

            var walletLock = await LockAccountAndWalletAsync(conn, tx, customerAccountId, ct);
            if (walletLock is null)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<ApproveRefundResponse>.Fail("WalletNotFound", "Customer wallet not found.", 404);
            }

            var entryId = Guid.NewGuid();
            await InsertLedgerEntryCoreAsync(conn, tx, new LedgerEntry
            {
                Id = entryId,
                WalletId = walletLock.Value.WalletId,
                PaymentId = paymentId,
                EntryType = LedgerEntryType.Refund,
                AvailableDelta = totalAmount,
                HeldDelta = 0.00m,
                CreatedAtUtc = nowUtc
            }, ct);
            await InsertAuditCoreAsync(conn, tx, new AuditRecord
            {
                Id = Guid.NewGuid(),
                LedgerEntryId = entryId,
                ActorUserId = actor.UserId,
                ActorType = actor.ActorType,
                Action = "CompletedPaymentRefunded",
                EntityType = "Payment",
                EntityId = paymentReference,
                NewValueJson = JsonSerializer.Serialize(new { RefundedAmount = totalAmount }),
                Reason = reason,
                OccurredAtUtc = nowUtc
            }, ct);

            await using (var updPay = new NpgsqlCommand("""
                UPDATE "Payments" SET "State" = 'Refunded', "UpdatedAtUtc" = @now WHERE "Id" = @pid;
                """, conn, tx))
            {
                updPay.Parameters.AddWithValue("now", nowUtc);
                updPay.Parameters.AddWithValue("pid", paymentId);
                await updPay.ExecuteNonQueryAsync(ct);
            }

            await using (var trCmd = new NpgsqlCommand("""
                INSERT INTO "PaymentStateTransitions" ("Id", "PaymentId", "FromState", "ToState", "Reason", "TransitionedAtUtc")
                VALUES (@id, @pid, 'Completed', 'Refunded', @reason, @now);
                """, conn, tx))
            {
                trCmd.Parameters.AddWithValue("id", Guid.NewGuid());
                trCmd.Parameters.AddWithValue("pid", paymentId);
                trCmd.Parameters.AddWithValue("reason", reason);
                trCmd.Parameters.AddWithValue("now", nowUtc);
                await trCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var rrCmd = new NpgsqlCommand("""
                UPDATE "RefundRequests"
                SET "Status" = 'Approved', "ResolvedAtUtc" = @now, "ResolvedByUserId" = @actorId, "ResolutionNote" = @reason
                WHERE "PaymentId" = @pid AND "Status" = 'Pending';
                """, conn, tx))
            {
                rrCmd.Parameters.AddWithValue("now", nowUtc);
                rrCmd.Parameters.AddWithValue("actorId", (object?)actor.UserId ?? DBNull.Value);
                rrCmd.Parameters.AddWithValue("reason", reason);
                rrCmd.Parameters.AddWithValue("pid", paymentId);
                await rrCmd.ExecuteNonQueryAsync(ct);
            }

            var balance = await ComputeBalanceCoreAsync(conn, tx, walletLock.Value.WalletId, customerAccountId, walletLock.Value.Currency, ct);
            await tx.CommitAsync(ct);
            return OperationResult<ApproveRefundResponse>.Ok(new ApproveRefundResponse(paymentId, paymentReference, totalAmount, balance, nowUtc));
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<OperationResult<RefundRequestRecord>> CreateRefundRequestAtomicAsync(
        string paymentReference,
        string reason,
        RequestActor actor,
        DateTime nowUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            Guid paymentId = Guid.Empty;
            string actualPaymentRef = paymentReference;
            Guid customerAccountId = Guid.Empty;
            Guid customerUserId = Guid.Empty;
            string? state = null;

            await using (var sel = new NpgsqlCommand("""
                SELECT p."Id", p."PaymentReference", p."CustomerAccountId", a."UserId", p."State"
                FROM "Payments" p
                JOIN "Accounts" a ON a."Id" = p."CustomerAccountId"
                WHERE p."PaymentReference" = @ref
                FOR UPDATE OF p;
                """, conn, tx))
            {
                sel.Parameters.AddWithValue("ref", paymentReference);
                await using var reader = await sel.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    paymentId = reader.GetGuid(0);
                    actualPaymentRef = reader.GetString(1);
                    customerAccountId = reader.GetGuid(2);
                    customerUserId = reader.GetGuid(3);
                    state = reader.GetString(4);
                }
            }

            if (state is null)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<RefundRequestRecord>.Fail("PaymentNotFound", $"Payment '{paymentReference}' not found.", 404);
            }

            if (customerUserId != actor.UserId)
            {
                await InsertAuditCoreAsync(conn, tx, new AuditRecord
                {
                    Id = Guid.NewGuid(),
                    ActorUserId = actor.UserId,
                    ActorType = actor.ActorType,
                    Action = "AccessDenied",
                    EntityType = "Payment",
                    EntityId = actualPaymentRef,
                    Reason = "Customer attempted to request refund for another customer's payment.",
                    OccurredAtUtc = nowUtc
                }, ct);
                await tx.CommitAsync(ct);
                return OperationResult<RefundRequestRecord>.Fail("Forbidden", "You can only request a refund for your own payments.", 403);
            }

            if (!string.Equals(state, "Completed", StringComparison.OrdinalIgnoreCase))
            {
                await tx.RollbackAsync(ct);
                return OperationResult<RefundRequestRecord>.Fail(
                    "InvalidStateForRefund",
                    $"Only Completed payments can be requested for refund. Current state: '{state}'.",
                    409);
            }

            var record = new RefundRequestRecord
            {
                Id = Guid.NewGuid(),
                PaymentId = paymentId,
                PaymentReference = actualPaymentRef,
                CustomerAccountId = customerAccountId,
                RequestedByUserId = actor.UserId,
                Reason = reason,
                Status = RefundRequestStatus.Pending,
                CreatedAtUtc = nowUtc
            };

            try
            {
                await using var ins = new NpgsqlCommand("""
                    INSERT INTO "RefundRequests" ("Id", "PaymentId", "PaymentReference", "CustomerAccountId", "RequestedByUserId", "Reason", "Status", "CreatedAtUtc")
                    VALUES (@id, @pid, @payRef, @accId, @userId, @reason, 'Pending', @now);
                    """, conn, tx);
                ins.Parameters.AddWithValue("id", record.Id);
                ins.Parameters.AddWithValue("pid", record.PaymentId);
                ins.Parameters.AddWithValue("payRef", record.PaymentReference);
                ins.Parameters.AddWithValue("accId", record.CustomerAccountId);
                ins.Parameters.AddWithValue("userId", (object?)record.RequestedByUserId ?? DBNull.Value);
                ins.Parameters.AddWithValue("reason", record.Reason);
                ins.Parameters.AddWithValue("now", record.CreatedAtUtc);
                await ins.ExecuteNonQueryAsync(ct);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                await tx.RollbackAsync(ct);
                return OperationResult<RefundRequestRecord>.Fail(
                    "DuplicateRefundRequest",
                    $"A pending refund request already exists for payment '{actualPaymentRef}'.",
                    409);
            }

            await InsertAuditCoreAsync(conn, tx, new AuditRecord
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
            }, ct);

            await tx.CommitAsync(ct);
            return OperationResult<RefundRequestRecord>.Ok(record, 201);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<IReadOnlyList<RefundRequestRecord>> GetRefundRequestsAsync(
        RefundRequestStatus? status,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT "Id", "PaymentId", "PaymentReference", "CustomerAccountId", "RequestedByUserId",
                   "Reason", "Status", "CreatedAtUtc", "ResolvedAtUtc", "ResolvedByUserId", "ResolutionNote"
            FROM "RefundRequests"
            WHERE (@status IS NULL OR "Status" = @status)
            ORDER BY "CreatedAtUtc" DESC;
            """, conn);
        cmd.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar)
        {
            Value = status.HasValue ? status.Value.ToString() : DBNull.Value
        });

        var list = new List<RefundRequestRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new RefundRequestRecord
            {
                Id = reader.GetGuid(0),
                PaymentId = reader.GetGuid(1),
                PaymentReference = reader.GetString(2),
                CustomerAccountId = reader.GetGuid(3),
                RequestedByUserId = reader.IsDBNull(4) ? null : reader.GetGuid(4),
                Reason = reader.GetString(5),
                Status = Enum.Parse<RefundRequestStatus>(reader.GetString(6)),
                CreatedAtUtc = reader.GetDateTime(7),
                ResolvedAtUtc = reader.IsDBNull(8) ? null : reader.GetDateTime(8),
                ResolvedByUserId = reader.IsDBNull(9) ? null : reader.GetGuid(9),
                ResolutionNote = reader.IsDBNull(10) ? null : reader.GetString(10)
            });
        }
        return list;
    }

    public async Task<DailyTotalsReport> GetDailyTotalsAsync(
        DateOnly cairoDate,
        DateTime windowStartUtc,
        DateTime windowEndUtc,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);

        await using var cmd = new NpgsqlCommand("""
            SELECT b."Id", b."Code", b."Name",
                   COUNT(p."Id")::int AS TotalCount,
                   COUNT(p."Id") FILTER (WHERE p."State" = 'Completed')::int AS CompletedCount,
                   COUNT(p."Id") FILTER (WHERE p."State" = 'Failed')::int AS FailedCount,
                   COALESCE(SUM(CASE WHEN p."State" = 'Completed' THEN p."PrincipalAmount" ELSE 0.00 END), 0.00) AS CompletedVolume,
                   COALESCE(SUM(CASE WHEN p."State" = 'Completed' THEN p."FeeAmount" ELSE 0.00 END), 0.00) AS TotalFeeIncome,
                   COALESCE(SUM(CASE WHEN p."State" = 'Completed' THEN p."AgentCommissionAmount" ELSE 0.00 END), 0.00) AS TotalCommission
            FROM "Payments" p
            JOIN "Services" s ON s."Id" = p."ServiceId"
            JOIN "Billers" b ON b."Id" = s."BillerId"
            WHERE p."CreatedAtUtc" >= @startUtc AND p."CreatedAtUtc" < @endUtc
            GROUP BY b."Id", b."Code", b."Name"
            ORDER BY b."Code";
            """, conn);
        cmd.Parameters.AddWithValue("startUtc", windowStartUtc);
        cmd.Parameters.AddWithValue("endUtc", windowEndUtc);

        var byBiller = new List<BillerDailyTotalDto>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            byBiller.Add(new BillerDailyTotalDto(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.GetInt32(4),
                reader.GetInt32(5),
                reader.GetDecimal(6),
                reader.GetDecimal(7),
                reader.GetDecimal(8)));
        }

        return new DailyTotalsReport(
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
    }

    private static async Task<(Guid WalletId, string Currency, AccountStatus AccountStatus)?> LockAccountAndWalletAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid accountId,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT w."Id", w."Currency", a."Status"
            FROM "Wallets" w
            JOIN "Accounts" a ON a."Id" = w."AccountId"
            WHERE a."Id" = @accountId
            FOR UPDATE OF w, a;
            """, conn, tx);
        cmd.Parameters.AddWithValue("accountId", accountId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }
        return (reader.GetGuid(0), reader.GetString(1).Trim(), Enum.Parse<AccountStatus>(reader.GetString(2)));
    }

    private static async Task<(Guid WalletId, Guid AccountId, string Currency)?> GetWalletInfoAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid accountId,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT "Id", "AccountId", "Currency" FROM "Wallets" WHERE "AccountId" = @accountId;
            """, conn, tx);
        cmd.Parameters.AddWithValue("accountId", accountId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2).Trim()) : null;
    }

    private static async Task<(Guid WalletId, Guid AccountId, string Currency)?> GetWalletInfoByUserIdAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid userId,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT w."Id", w."AccountId", w."Currency"
            FROM "Wallets" w
            JOIN "Accounts" a ON a."Id" = w."AccountId"
            WHERE a."UserId" = @userId;
            """, conn, tx);
        cmd.Parameters.AddWithValue("userId", userId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2).Trim()) : null;
    }

    private static async Task<bool> IsAccountBlockedCoreAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid accountId,
        AccountStatus status,
        DateTime nowUtc,
        CancellationToken ct)
    {
        if (status == AccountStatus.Blocked)
        {
            return true;
        }
        await using var cmd = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT 1 FROM "AccountBlocks"
                WHERE "AccountId" = @accountId
                  AND "UnblockedAtUtc" IS NULL
                  AND ("ExpiresAtUtc" IS NULL OR "ExpiresAtUtc" > @now)
            );
            """, conn, tx);
        cmd.Parameters.AddWithValue("accountId", accountId);
        cmd.Parameters.AddWithValue("now", nowUtc);
        var exists = await cmd.ExecuteScalarAsync(ct);
        return exists is bool b && b;
    }

    private static async Task<WalletBalance> ComputeBalanceCoreAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid walletId,
        Guid accountId,
        string currency,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT COALESCE(SUM("AvailableDelta"), 0.00), COALESCE(SUM("HeldDelta"), 0.00)
            FROM "LedgerEntries" WHERE "WalletId" = @walletId;
            """, conn, tx);
        cmd.Parameters.AddWithValue("walletId", walletId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new WalletBalance(walletId, accountId, currency, reader.GetDecimal(0), reader.GetDecimal(1));
    }

    private static async Task InsertLedgerEntryCoreAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        LedgerEntry entry,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO "LedgerEntries" ("Id", "WalletId", "PaymentId", "InitiatingAgentUserId",
                                         "EntryType", "AvailableDelta", "HeldDelta", "CreatedAtUtc")
            VALUES (@id, @walletId, @paymentId, @agentId, @entryType, @availDelta, @heldDelta, @createdAt);
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", entry.Id);
        cmd.Parameters.AddWithValue("walletId", entry.WalletId);
        cmd.Parameters.AddWithValue("paymentId", (object?)entry.PaymentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("agentId", (object?)entry.InitiatingAgentUserId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("entryType", entry.EntryType.ToString());
        cmd.Parameters.Add(new NpgsqlParameter("availDelta", NpgsqlDbType.Numeric) { Value = entry.AvailableDelta });
        cmd.Parameters.Add(new NpgsqlParameter("heldDelta", NpgsqlDbType.Numeric) { Value = entry.HeldDelta });
        cmd.Parameters.AddWithValue("createdAt", entry.CreatedAtUtc);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task InsertAuditCoreAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        AuditRecord record,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO "AuditRecords" ("Id", "LedgerEntryId", "ActorUserId", "ActorType", "Action",
                                        "EntityType", "EntityId", "OldValueJson", "NewValueJson", "Reason", "OccurredAtUtc")
            VALUES (@id, @ledgerId, @actorId, @actorType, @action, @entityType, @entityId, @oldJson, @newJson, @reason, @occurredAt);
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", record.Id);
        cmd.Parameters.AddWithValue("ledgerId", (object?)record.LedgerEntryId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("actorId", (object?)record.ActorUserId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("actorType", record.ActorType);
        cmd.Parameters.AddWithValue("action", record.Action);
        cmd.Parameters.AddWithValue("entityType", record.EntityType);
        cmd.Parameters.AddWithValue("entityId", record.EntityId);
        cmd.Parameters.AddWithValue("oldJson", (object?)record.OldValueJson ?? DBNull.Value);
        cmd.Parameters.AddWithValue("newJson", (object?)record.NewValueJson ?? DBNull.Value);
        cmd.Parameters.AddWithValue("reason", record.Reason);
        cmd.Parameters.AddWithValue("occurredAt", record.OccurredAtUtc);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static User MapUser(NpgsqlDataReader reader, int offset = 0) => new()
    {
        Id = reader.GetGuid(offset + 0),
        Role = Enum.Parse<UserRole>(reader.GetString(offset + 1)),
        FullName = reader.GetString(offset + 2),
        PhoneNumber = reader.GetString(offset + 3),
        PasswordHash = reader.GetString(offset + 4),
        TerminalCode = reader.IsDBNull(offset + 5) ? null : reader.GetString(offset + 5),
        IsActive = reader.GetBoolean(offset + 6),
        CreatedAtUtc = reader.GetDateTime(offset + 7),
        EmailAddress = reader.IsDBNull(offset + 8) ? null : reader.GetString(offset + 8)
    };

    private static LedgerEntry MapLedgerEntry(NpgsqlDataReader reader) => new()
    {
        Id = reader.GetGuid(0),
        WalletId = reader.GetGuid(1),
        PaymentId = reader.IsDBNull(2) ? null : reader.GetGuid(2),
        InitiatingAgentUserId = reader.IsDBNull(3) ? null : reader.GetGuid(3),
        EntryType = Enum.Parse<LedgerEntryType>(reader.GetString(4)),
        AvailableDelta = reader.GetDecimal(5),
        HeldDelta = reader.GetDecimal(6),
        CreatedAtUtc = reader.GetDateTime(7),
        PaymentReference = reader.IsDBNull(8) ? null : reader.GetString(8)
    };

    private static BillerServiceItem MapService(NpgsqlDataReader reader) => new()
    {
        Id = reader.GetGuid(0),
        BillerId = reader.GetGuid(1),
        Name = reader.GetString(2),
        ServiceType = reader.GetString(3),
        RequiredFieldsSchema = reader.GetString(4),
        MinAmount = reader.GetDecimal(5),
        MaxAmount = reader.GetDecimal(6),
        IsActive = reader.GetBoolean(7)
    };

    private static FeeRule MapFeeRule(NpgsqlDataReader reader) => new()
    {
        Id = reader.GetGuid(0),
        ServiceId = reader.GetGuid(1),
        CalculationType = reader.GetString(2),
        FixedAmount = reader.IsDBNull(3) ? null : reader.GetDecimal(3),
        PercentageRate = reader.IsDBNull(4) ? null : reader.GetDecimal(4),
        MinFeeAmount = reader.IsDBNull(5) ? null : reader.GetDecimal(5),
        TierThreshold = reader.IsDBNull(6) ? null : reader.GetDecimal(6),
        TierLowFee = reader.IsDBNull(7) ? null : reader.GetDecimal(7),
        TierHighFee = reader.IsDBNull(8) ? null : reader.GetDecimal(8),
        Version = reader.GetInt32(9),
        EffectiveFromUtc = reader.GetDateTime(10),
        EffectiveToUtc = reader.IsDBNull(11) ? null : reader.GetDateTime(11),
        UpdatedAtUtc = reader.GetDateTime(12)
    };
}
