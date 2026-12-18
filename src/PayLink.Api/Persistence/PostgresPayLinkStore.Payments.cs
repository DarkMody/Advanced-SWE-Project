using System.Data;
using System.Text.Json;
using Npgsql;
using PayLink.Api.BillerIntegration.Callbacks;
using PayLink.Api.BillerIntegration.Reconciliation;
using PayLink.Api.BillerIntegration.Requery;
using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Modules.Audit;
using PayLink.Api.Payments;
using PayLink.Api.Shared;
using Snapshot = PayLink.Api.Payments.PaymentSnapshot;
using DaySnapshot = PayLink.Api.BillerIntegration.Reconciliation.PaymentSnapshot;

namespace PayLink.Api.Persistence;

public sealed partial class PostgresPayLinkStore : IPaymentRecordStore
{
    private const string SnapshotSql = """
        SELECT p."Id", p."PaymentReference", p."State", p."PrincipalAmount", p."FeeAmount", p."TotalAmount",
               p."CustomerInputEncrypted", p."ServiceId", b."Code", p."BillerReference", p."FailureReason", p."CustomerAccountId"
        FROM "Payments" p
        JOIN "Services" s ON s."Id" = p."ServiceId"
        JOIN "Billers" b ON b."Id" = s."BillerId"
        """;

    // Every payment operation runs in one READ COMMITTED transaction; row locks serialize competing requests.
    private async Task<T> InTransaction<T>(Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> action, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var result = await action(conn, tx);
        await tx.CommitAsync(ct);
        return result;
    }

    private static NpgsqlCommand Sql(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        var command = new NpgsqlCommand(sql, conn, tx);
        foreach (var (name, value) in args)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private async Task ExecuteAsync(string sql, CancellationToken ct, params (string, object?)[] args) =>
        await InTransaction(async (conn, tx) => await Sql(conn, tx, sql, args).ExecuteNonQueryAsync(ct), ct);

    private static async Task<Snapshot?> ReadSnapshotAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string where, object value, CancellationToken ct)
    {
        await using var command = Sql(conn, tx, SnapshotSql + " WHERE " + where, ("v", value));
        await using var r = await command.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct)
            ? new Snapshot(r.GetGuid(0), r.GetString(1), Enum.Parse<PaymentState>(r.GetString(2)), r.GetDecimal(3),
                r.GetDecimal(4), r.GetDecimal(5), r.GetString(6), r.GetGuid(7), r.GetString(8),
                r.IsDBNull(9) ? null : r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10), r.GetGuid(11))
            : null;
    }

    public Task<SubmissionResult> TryBeginAsync(PaymentCommand command, FraudCheck fraudChecks, CancellationToken cancellationToken) =>
        InTransaction(async (conn, tx) =>
        {
            var ct = cancellationToken;
            var now = DateTime.UtcNow;
            var customerId = command.CustomerAccountId;
            var agentId = command.InitiatingAgentAccountId;

            // Lock first: the duplicate lookup, fraud counters and balance below are then all consistent.
            var wallet = await LockAccountAndWalletAsync(conn, tx, customerId, ct)
                ?? throw new ArgumentException("Customer account was not found.");

            string? oldHash = null;
            var oldPayment = Guid.Empty;
            await using (var lookup = Sql(conn, tx, """
                SELECT "RequestHash", "PaymentId" FROM "IdempotencyRecords"
                WHERE "CustomerAccountId" = @c AND "IdempotencyKey" = @k;
                """, ("c", customerId), ("k", command.IdempotencyKey)))
            await using (var r = await lookup.ExecuteReaderAsync(ct))
            {
                if (await r.ReadAsync(ct))
                    (oldHash, oldPayment) = (r.GetString(0), r.GetGuid(1));
            }

            if (oldHash is not null)
            {
                return oldHash == command.RequestHash
                    ? new SubmissionResult(SubmissionKind.Duplicate, (await ReadSnapshotAsync(conn, tx, """p."Id" = @v""", oldPayment, ct))!)
                    : throw new IdempotencyConflictException();
            }

            async Task<T> Scalar<T>(string sql, params (string, object?)[] args)
            {
                await using var c = Sql(conn, tx, sql, args);
                return (T)Convert.ChangeType((await c.ExecuteScalarAsync(ct))!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
            }
            Task<int> Config(string key) => Scalar<int>("""SELECT "ConfigValue" FROM "SystemConfigurations" WHERE "ConfigKey" = @k;""", ("k", key));
            Task<decimal> Limit(string column) => Scalar<decimal>(
                $"""SELECT l."{column}" FROM "PaymentLimits" l JOIN "Accounts" a ON a."VerificationLevel" = l."VerificationLevel" WHERE a."Id" = @c;""", ("c", customerId));

            var window = TimeSpan.FromSeconds(await Config("VelocityWindowSeconds"));
            var block = TimeSpan.FromMinutes(await Config("VelocityBlockDurationMinutes"));
            const string Attempts = """SELECT COUNT(*) FROM "PaymentSubmissionAttempts" WHERE "CustomerAccountId" = @c AND "SubmittedAtUtc" > @since""";

            var agentUserId = (Guid?)null;
            var agentBlocked = false;
            var payerWallet = wallet; // the customer's wallet pays, unless an agent is paying
            var payerAccountId = customerId;
            if (agentId is { } agent)
            {
                var info = await LockAccountAndWalletAsync(conn, tx, agent, ct) ?? throw new ArgumentException("Agent account was not found.");
                payerWallet = info;
                payerAccountId = agent;
                agentBlocked = await IsAccountBlockedCoreAsync(conn, tx, agent, info.AccountStatus, now, ct);
                await using var c = Sql(conn, tx, """SELECT "UserId" FROM "Accounts" WHERE "Id" = @a;""", ("a", agent));
                agentUserId = (Guid)(await c.ExecuteScalarAsync(ct))!;
            }

            var decision = fraudChecks.Evaluate(new FraudCheckContext(
                customerId, agentId, command.PrincipalAmount,
                await Scalar<decimal>("""
                    SELECT COALESCE(SUM("PrincipalAmount"), 0) FROM "Payments"
                    WHERE "CustomerAccountId" = @c AND "CreatedAtUtc" >= @day AND "State" NOT IN ('Rejected', 'Failed', 'Refunded');
                    """, ("c", customerId), ("day", PaymentRules.StartOfCairoDayUtc(now))),
                await Scalar<int>(Attempts, ("c", customerId), ("since", now - window)),
                agentId is null ? 0 : await Scalar<int>(Attempts + """ AND "InitiatingAgentAccountId" = @a""",
                    ("c", customerId), ("since", now - window), ("a", agentId)),
                await IsAccountBlockedCoreAsync(conn, tx, customerId, wallet.AccountStatus, now, ct),
                agentBlocked,
                await Limit("MinPaymentAmount"), await Limit("MaxPaymentAmount"), await Limit("DailyLimitAmount"),
                await Config("VelocityMaxAttempts"), window, block));

            var total = command.PrincipalAmount + command.FeeAmount;
            var rejection = decision.RejectionReason;
            if (decision.IsAllowed)
            {
                var balance = await ComputeBalanceCoreAsync(conn, tx, payerWallet.WalletId, payerAccountId, payerWallet.Currency, ct);
                if (balance.AvailableBalance < total)
                    rejection = $"Insufficient funds. Available: {balance.AvailableBalance:F2} EGP, required: {total:F2} EGP.";
            }

            var id = Guid.NewGuid();
            var reference = PaymentRules.NewReference();
            var state = rejection is null ? PaymentState.FundsHeld : PaymentState.Rejected;
            var input = JsonSerializer.Deserialize<Dictionary<string, string>>(command.CustomerInputData);
            await Sql(conn, tx, """
                INSERT INTO "Payments" ("Id", "PaymentReference", "CustomerAccountId", "InitiatingAgentAccountId", "ServiceId",
                    "CustomerIdentifierMasked", "CustomerInputEncrypted", "PrincipalAmount", "FeeAmount", "TotalAmount",
                    "AgentCommissionAmount", "State", "FailureReason", "CreatedAtUtc", "UpdatedAtUtc")
                VALUES (@id, @ref, @c, @a, @s, @mask, @input, @p, @f, @t, @com, @state, @reason, @now, @now);
                INSERT INTO "IdempotencyRecords" ("Id", "CustomerAccountId", "IdempotencyKey", "RequestHash", "PaymentId", "CreatedAtUtc")
                VALUES (gen_random_uuid(), @c, @key, @hash, @id, @now);
                INSERT INTO "PaymentSubmissionAttempts" ("Id", "CustomerAccountId", "InitiatingAgentAccountId", "IdempotencyKey",
                    "PaymentId", "WasRejected", "RejectionReason", "SubmittedAtUtc")
                VALUES (gen_random_uuid(), @c, @a, @key, @id, @rejected, @reason, @now);
                """,
                ("id", id), ("ref", reference), ("c", customerId), ("a", agentId), ("s", command.ServiceId),
                ("mask", MaskingHelper.MaskIdentifier(input?.Values.FirstOrDefault())), ("input", command.CustomerInputData),
                ("p", command.PrincipalAmount), ("f", command.FeeAmount), ("t", total), ("com", command.AgentCommissionAmount),
                ("state", state.ToString()), ("reason", rejection), ("now", now), ("key", command.IdempotencyKey),
                ("hash", command.RequestHash), ("rejected", rejection is not null)).ExecuteNonQueryAsync(ct);

            foreach (var blocked in new[] { decision.BlockCustomer ? customerId : (Guid?)null, decision.BlockAgent ? agentId : null })
            {
                if (blocked is { } account)
                {
                    await Sql(conn, tx, """
                        INSERT INTO "AccountBlocks" ("Id", "AccountId", "BlockType", "Reason", "BlockedAtUtc", "ExpiresAtUtc")
                        VALUES (gen_random_uuid(), @a, 'VelocityAuto', @reason, @now, @until);
                        """, ("a", account), ("reason", rejection), ("now", now), ("until", now + block)).ExecuteNonQueryAsync(ct);
                }
            }

            await AddTransitionAsync(conn, tx, id, null, PaymentState.Initiated, "Payment submitted.", ct);
            await AddTransitionAsync(conn, tx, id, PaymentState.Initiated, state, rejection ?? "Funds held.", ct);
            if (rejection is null)
                await MoveMoneyAsync(conn, tx, payerWallet.WalletId, id, reference, LedgerEntryType.Hold, -total, total, agentUserId, ct);
            await AuditPaymentAsync(conn, tx, reference, "Payment" + state, rejection ?? "Funds held.", ct);

            var payment = (await ReadSnapshotAsync(conn, tx, """p."Id" = @v""", id, ct))!;
            return new SubmissionResult(rejection is null ? SubmissionKind.Created : SubmissionKind.Rejected, payment, rejection);
        }, cancellationToken);

    public Task<(Snapshot Payment, bool Applied)> MoveAsync(
        Guid paymentId, PaymentState target, string reason, string? billerReference, CancellationToken cancellationToken) =>
        InTransaction<(Snapshot, bool)>(async (conn, tx) =>
        {
            var ct = cancellationToken;
            // Payment row first, then wallets: the same order as refund approval.
            await Sql(conn, tx, """SELECT 1 FROM "Payments" WHERE "Id" = @id FOR UPDATE;""", ("id", paymentId)).ExecuteNonQueryAsync(ct);
            var payment = await ReadSnapshotAsync(conn, tx, """p."Id" = @v""", paymentId, ct)
                ?? throw new ArgumentException("Payment was not found.");
            if (PaymentRules.IsFinal(payment.State) || payment.State == target)
                return (payment, false);
            if (!PaymentStatePolicy.CanTransition(payment.State, target))
                throw new InvalidPaymentTransitionException(payment.State, target);

            if (target is PaymentState.Completed or PaymentState.Failed)
            {
                Guid customerId;
                var agentId = (Guid?)null;
                var commission = 0m;
                await using (var c = Sql(conn, tx, """
                    SELECT "CustomerAccountId", "InitiatingAgentAccountId", "AgentCommissionAmount" FROM "Payments" WHERE "Id" = @id;
                    """, ("id", paymentId)))
                await using (var r = await c.ExecuteReaderAsync(ct))
                {
                    await r.ReadAsync(ct);
                    customerId = r.GetGuid(0);
                    agentId = r.IsDBNull(1) ? null : r.GetGuid(1);
                    commission = r.GetDecimal(2);
                }

                var wallet = await LockAccountAndWalletAsync(conn, tx, customerId, ct)
                    ?? throw new InvalidOperationException("Customer wallet was not found.");
                var agent = agentId is null ? null : await LockAccountAndWalletAsync(conn, tx, agentId.Value, ct);
                var agentUserId = (Guid?)null;
                // The wallet that was charged at submission: the agent's when an agent paid, otherwise the customer's.
                var payerWalletId = agent is { } payingAgent ? payingAgent.WalletId : wallet.WalletId;
                if (agentId is not null)
                {
                    await using var c = Sql(conn, tx, """SELECT "UserId" FROM "Accounts" WHERE "Id" = @a;""", ("a", agentId));
                    agentUserId = (Guid)(await c.ExecuteScalarAsync(ct))!;
                }

                Task Money(LedgerEntryType type, Guid walletId, decimal available, decimal held) =>
                    MoveMoneyAsync(conn, tx, walletId, paymentId, payment.PaymentReference, type, available, held, agentUserId, ct);

                if (target == PaymentState.Failed)
                {
                    await Money(LedgerEntryType.ReleaseHold, payerWalletId, payment.TotalAmount, -payment.TotalAmount);
                }
                else
                {
                    await Money(LedgerEntryType.FinalCharge, payerWalletId, 0, -payment.PrincipalAmount);
                    if (payment.FeeAmount > 0)
                        await Money(LedgerEntryType.FeeIncome, payerWalletId, 0, -payment.FeeAmount);
                    if (agent is not null && commission > 0)
                        await Money(LedgerEntryType.AgentCommission, agent.Value.WalletId, commission, 0);
                }
            }

            await AddTransitionAsync(conn, tx, paymentId, payment.State, target, reason, ct);
            var stored = target;
            if (target == PaymentState.Failed)
            {
                stored = PaymentState.Refunded;
                await AddTransitionAsync(conn, tx, paymentId, target, stored, "Held money returned to the wallet.", ct);
            }

            await Sql(conn, tx, """
                UPDATE "Payments" SET "State" = @state, "BillerReference" = COALESCE(@br, "BillerReference"),
                    "FailureReason" = @failure, "UpdatedAtUtc" = @now,
                    "NextQueryAtUtc" = CASE WHEN @final THEN NULL ELSE "NextQueryAtUtc" END
                WHERE "Id" = @id;
                """,
                ("state", stored.ToString()), ("br", billerReference), ("now", DateTime.UtcNow), ("id", paymentId),
                ("failure", target is PaymentState.Failed or PaymentState.Unknown ? reason[..Math.Min(reason.Length, 255)] : null),
                ("final", PaymentRules.IsFinal(target))).ExecuteNonQueryAsync(ct);
            await AuditPaymentAsync(conn, tx, payment.PaymentReference, "Payment" + target, reason, ct);
            return ((await ReadSnapshotAsync(conn, tx, """p."Id" = @v""", paymentId, ct))!, true);
        }, cancellationToken);

    private static async Task MoveMoneyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid walletId, Guid paymentId,
        string reference, LedgerEntryType type, decimal available, decimal held, Guid? agentUserId, CancellationToken ct)
    {
        var entry = new LedgerEntry
        {
            Id = Guid.NewGuid(),
            WalletId = walletId,
            PaymentId = paymentId,
            InitiatingAgentUserId = agentUserId,
            EntryType = type,
            AvailableDelta = available,
            HeldDelta = held,
            CreatedAtUtc = DateTime.UtcNow
        };
        await InsertLedgerEntryCoreAsync(conn, tx, entry, ct);
        await InsertAuditCoreAsync(conn, tx, new AuditRecord
        {
            Id = Guid.NewGuid(),
            LedgerEntryId = entry.Id,
            ActorType = "System",
            Action = type.ToString(),
            EntityType = "Payment",
            EntityId = reference,
            Reason = $"{type} for payment {reference}",
            OccurredAtUtc = entry.CreatedAtUtc
        }, ct);
    }

    private static Task AuditPaymentAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string reference, string action, string reason, CancellationToken ct) =>
        InsertAuditCoreAsync(conn, tx, new AuditRecord
        {
            Id = Guid.NewGuid(),
            ActorType = "System",
            Action = action,
            EntityType = "Payment",
            EntityId = reference,
            Reason = reason,
            OccurredAtUtc = DateTime.UtcNow
        }, ct);

    private static async Task AddTransitionAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid paymentId,
        PaymentState? from, PaymentState to, string reason, CancellationToken ct) =>
        await Sql(conn, tx, """
            INSERT INTO "PaymentStateTransitions" ("Id", "PaymentId", "FromState", "ToState", "Reason", "TransitionedAtUtc")
            VALUES (gen_random_uuid(), @p, @from, @to, @reason, @now);
            """, ("p", paymentId), ("from", from?.ToString()), ("to", to.ToString()),
            ("reason", reason[..Math.Min(reason.Length, 255)]), ("now", DateTime.UtcNow)).ExecuteNonQueryAsync(ct);

    public Task<Snapshot> GetAsync(Guid paymentId, CancellationToken cancellationToken) =>
        InTransaction(async (conn, tx) => (await ReadSnapshotAsync(conn, tx, """p."Id" = @v""", paymentId, cancellationToken))!, cancellationToken);

    public Task<Snapshot?> FindByReferenceAsync(string reference, CancellationToken ct) =>
        InTransaction((conn, tx) => ReadSnapshotAsync(conn, tx, """p."PaymentReference" = @v""", reference, ct), ct);

    public Task<bool> HasActivePromotionAsync(Guid billerId, DateTime nowUtc, CancellationToken ct) =>
        InTransaction(async (conn, tx) => (bool)(await Sql(conn, tx, """
            SELECT EXISTS (SELECT 1 FROM "Promotions" WHERE "BillerId" = @b AND "IsActive"
                           AND "StartDateUtc" <= @now AND "EndDateUtc" >= @now);
            """, ("b", billerId), ("now", nowUtc)).ExecuteScalarAsync(ct))!, ct);

    public Task<IReadOnlyList<UnknownPayment>> GetDueAsync(DateTimeOffset now, int limit, CancellationToken ct) =>
        InTransaction<IReadOnlyList<UnknownPayment>>(async (conn, tx) =>
        {
            await using var command = Sql(conn, tx, """
                SELECT p."PaymentReference", b."Code", p."QueryAttempts" FROM "Payments" p
                JOIN "Services" s ON s."Id" = p."ServiceId" JOIN "Billers" b ON b."Id" = s."BillerId"
                WHERE p."NextQueryAtUtc" <= @now AND p."State" IN ('SentToBiller', 'Unknown')
                ORDER BY p."NextQueryAtUtc" LIMIT @limit;
                """, ("now", now.UtcDateTime), ("limit", limit));
            await using var r = await command.ExecuteReaderAsync(ct);
            var due = new List<UnknownPayment>();
            while (await r.ReadAsync(ct))
                due.Add(new UnknownPayment(r.GetString(0), r.GetString(1), r.GetInt32(2)));
            return due;
        }, ct);

    public async Task ScheduleNextAsync(string reference, int attemptsDone, DateTimeOffset? nextQueryAt, CancellationToken ct)
    {
        await ExecuteAsync("""
            UPDATE "Payments" SET "QueryAttempts" = @n,
                "NextQueryAtUtc" = CASE WHEN "State" IN ('FundsHeld', 'SentToBiller', 'Unknown') THEN @next::timestamptz END
            WHERE "PaymentReference" = @ref;
            """, ct, ("n", attemptsDone), ("next", nextQueryAt?.UtcDateTime), ("ref", reference));

        // Out of retries while still waiting for a callback: hand it to reconciliation as Unknown.
        if (nextQueryAt is null && await FindByReferenceAsync(reference, ct) is { State: PaymentState.SentToBiller } payment)
            await MoveAsync(payment.Id, PaymentState.Unknown, "No answer after all re-queries.", null, ct);
    }

    public Task RecordAsync(CallbackRecord record, CancellationToken ct) => ExecuteAsync("""
        INSERT INTO "PaymentAttempts" ("Id", "PaymentId", "AttemptNumber", "AttemptType", "RequestPayload", "Outcome",
            "IsDuplicateCallback", "AttemptedAtUtc")
        SELECT gen_random_uuid(), p."Id", 1 + (SELECT COUNT(*) FROM "PaymentAttempts" a WHERE a."PaymentId" = p."Id"),
            'Callback', @payload, @outcome, @duplicate, @at
        FROM "Payments" p WHERE p."PaymentReference" = @ref;
        """, ct, ("payload", record.Payload), ("outcome", record.Result), ("duplicate", record.IsDuplicate),
        ("at", record.ReceivedAt.UtcDateTime), ("ref", record.PaymentReference));

    public Task<IReadOnlyList<DaySnapshot>> GetForDayAsync(string billerCode, DateOnly date, CancellationToken ct) =>
        InTransaction<IReadOnlyList<DaySnapshot>>(async (conn, tx) =>
        {
            var start = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            await using var command = Sql(conn, tx, """
                SELECT p."PaymentReference", b."Code", p."State", p."PrincipalAmount", p."BillerReference" FROM "Payments" p
                JOIN "Services" s ON s."Id" = p."ServiceId" JOIN "Billers" b ON b."Id" = s."BillerId"
                WHERE UPPER(b."Code") = UPPER(@code) AND p."CreatedAtUtc" >= @start AND p."CreatedAtUtc" < @end;
                """, ("code", billerCode), ("start", start), ("end", start.AddDays(1)));
            await using var r = await command.ExecuteReaderAsync(ct);
            var list = new List<DaySnapshot>();
            while (await r.ReadAsync(ct))
                list.Add(new DaySnapshot(r.GetString(0), r.GetString(1), r.GetString(2), r.GetDecimal(3), r.IsDBNull(4) ? null : r.GetString(4)));
            return list;
        }, ct);

    public async Task SaveAsync(ReconciliationReport report, CancellationToken ct)
    {
        await ExecuteAsync("""
            INSERT INTO "ReconciliationReports" ("ReportDate", "ReportJson") VALUES (@d, @json::jsonb)
            ON CONFLICT ("ReportDate") DO UPDATE SET "ReportJson" = EXCLUDED."ReportJson";
            """, ct, ("d", report.Date), ("json", JsonSerializer.Serialize(report)));
        foreach (var item in report.Items.Where(i => i.NeedsReview && i.PaymentReference is not null))
        {
            await ExecuteAsync("""UPDATE "Payments" SET "IsReconciliationFlagged" = TRUE, "ReconciliationNote" = @note WHERE "PaymentReference" = @ref;""",
                ct, ("note", item.Result), ("ref", item.PaymentReference));
        }
    }

    public Task<ReconciliationReport?> GetAsync(DateOnly date, CancellationToken ct) =>
        InTransaction(async (conn, tx) =>
        {
            var json = await Sql(conn, tx, """SELECT "ReportJson"::text FROM "ReconciliationReports" WHERE "ReportDate" = @d;""", ("d", date))
                .ExecuteScalarAsync(ct) as string;
            return json is null ? null : JsonSerializer.Deserialize<ReconciliationReport>(json);
        }, ct);

    public async Task<bool> MarkReviewedAsync(Guid itemId, string reviewer, DateTimeOffset at, CancellationToken ct)
    {
        var date = await InTransaction(async (conn, tx) => await Sql(conn, tx, """
            SELECT to_char("ReportDate", 'YYYY-MM-DD') FROM "ReconciliationReports" WHERE "ReportJson" @> @probe::jsonb LIMIT 1;
            """, ("probe", JsonSerializer.Serialize(new { Items = new[] { new { Id = itemId } } }))).ExecuteScalarAsync(ct) as string, ct);
        if (date is null)
            return false;

        var report = (await GetAsync(DateOnly.ParseExact(date, "yyyy-MM-dd"), ct))!;
        var items = report.Items.Select(i => i.Id == itemId ? i with { IsReviewed = true, ReviewedBy = reviewer, ReviewedAt = at } : i).ToList();
        await SaveAsync(report with { Items = items }, ct);
        return true;
    }
}
