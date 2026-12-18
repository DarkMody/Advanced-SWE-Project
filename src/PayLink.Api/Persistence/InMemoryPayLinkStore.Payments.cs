using PayLink.Api.BillerIntegration.Callbacks;
using PayLink.Api.BillerIntegration.Reconciliation;
using PayLink.Api.BillerIntegration.Requery;
using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Modules.Support;
using PayLink.Api.Payments;
using PayLink.Api.Shared;
using Snapshot = PayLink.Api.Payments.PaymentSnapshot;
using DaySnapshot = PayLink.Api.BillerIntegration.Reconciliation.PaymentSnapshot;

namespace PayLink.Api.Persistence;

public sealed partial class InMemoryPayLinkStore : IPaymentRecordStore
{
    private sealed class Extra
    {
        public required string Input { get; init; }
        public Guid? AgentUserId { get; init; }
        public int QueryAttempts { get; set; }
        public DateTimeOffset? NextQueryAt { get; set; }
    }

    // One gate for payment operations; wallet money itself still moves through the wallet-locked methods.
    private readonly SemaphoreSlim _paymentGate = new(1, 1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Extra> _extras = new();
    private readonly Dictionary<(Guid, string), (string Hash, Guid PaymentId)> _idempotency = [];
    private readonly List<(Guid Customer, Guid? Agent, DateTime At)> _submissions = [];
    private readonly Dictionary<DateOnly, ReconciliationReport> _reports = [];

    private async Task<T> Gated<T>(Func<Task<T>> action, CancellationToken ct)
    {
        await _paymentGate.WaitAsync(ct);
        try
        { return await action(); }
        finally { _paymentGate.Release(); }
    }

    public Task<SubmissionResult> TryBeginAsync(PaymentCommand command, FraudCheck fraudChecks, CancellationToken cancellationToken) =>
        Gated(async () =>
        {
            var now = DateTime.UtcNow;
            var customerId = command.CustomerAccountId;
            if (_idempotency.TryGetValue((customerId, command.IdempotencyKey), out var earlier))
            {
                return earlier.Hash == command.RequestHash
                    ? new SubmissionResult(SubmissionKind.Duplicate, ToSnapshot(earlier.PaymentId))
                    : throw new IdempotencyConflictException();
            }

            var account = _accounts[customerId];
            var agentId = command.InitiatingAgentAccountId;
            var limit = _paymentLimits[account.VerificationLevel.ToString()];
            int Config(string key) => int.Parse(_systemConfigs[key].ConfigValue);
            var window = TimeSpan.FromSeconds(Config("VelocityWindowSeconds"));
            var block = TimeSpan.FromMinutes(Config("VelocityBlockDurationMinutes"));
            var dayStart = PaymentRules.StartOfCairoDayUtc(now);
            BillerCatalog_Service(command.ServiceId, out var service, out var biller);

            PaymentSummaryRecord payment;
            decimal today;
            lock (_catalogLock)
            {
                today = _payments.Values
                    .Where(p => p.CustomerAccountId == customerId && p.CreatedAtUtc >= dayStart
                        && p.State is not ("Rejected" or "Failed" or "Refunded"))
                    .Sum(p => p.PrincipalAmount);
            }

            var decision = fraudChecks.Evaluate(new FraudCheckContext(
                customerId, agentId, command.PrincipalAmount, today,
                _submissions.Count(s => s.Customer == customerId && s.At > now - window),
                _submissions.Count(s => s.Customer == customerId && s.Agent == agentId && s.At > now - window),
                IsAccountBlocked(customerId, now),
                agentId is not null && IsAccountBlocked(agentId.Value, now),
                limit.MinPaymentAmount, limit.MaxPaymentAmount, limit.DailyLimitAmount,
                Config("VelocityMaxAttempts"), window, block));
            _submissions.Add((customerId, agentId, now));

            payment = new PaymentSummaryRecord
            {
                Id = Guid.NewGuid(),
                PaymentReference = PaymentRules.NewReference(),
                CustomerAccountId = customerId,
                InitiatingAgentAccountId = agentId,
                ServiceId = command.ServiceId,
                BillerCode = biller.Code,
                BillerName = biller.Name,
                ServiceName = service.Name,
                CustomerIdentifierMasked = Mask(command.CustomerInputData),
                PrincipalAmount = command.PrincipalAmount,
                FeeAmount = command.FeeAmount,
                TotalAmount = command.PrincipalAmount + command.FeeAmount,
                AgentCommissionAmount = command.AgentCommissionAmount,
                State = nameof(PaymentState.Initiated),
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            _extras[payment.Id] = new Extra
            {
                Input = command.CustomerInputData,
                AgentUserId = agentId is null ? null : _accounts[agentId.Value].UserId
            };
            Save(payment, null, PaymentState.Initiated, "Payment submitted.");
            _idempotency[(customerId, command.IdempotencyKey)] = (command.RequestHash, payment.Id);

            var rejection = decision.RejectionReason;
            if (decision.BlockCustomer || decision.BlockAgent)
            {
                lock (_catalogLock)
                {
                    foreach (var blocked in new[] { decision.BlockCustomer ? customerId : (Guid?)null, decision.BlockAgent ? agentId : null })
                    {
                        if (blocked is { } id)
                            _accountBlocks.Add(new AccountBlock { Id = Guid.NewGuid(), AccountId = id, BlockType = BlockType.VelocityAuto, Reason = rejection!, BlockedAtUtc = now, ExpiresAtUtc = now + block });
                    }
                }
            }

            if (decision.IsAllowed)
            {
                // The agent pays from the agent's own wallet; otherwise the customer's wallet pays.
                var hold = await HoldFundsAtomicAsync(
                    new HoldFundsRequest(agentId ?? customerId, payment.Id, payment.PaymentReference, payment.TotalAmount),
                    RequestActor.System, now, CancellationToken.None);
                rejection = hold.IsSuccess ? null : hold.ErrorMessage;
            }

            var next = rejection is null ? PaymentState.FundsHeld : PaymentState.Rejected;
            Save(payment with { State = next.ToString(), FailureReason = rejection }, PaymentState.Initiated, next, rejection ?? "Funds held.");
            await InsertAuditRecordAsync(PaymentAudit(payment.PaymentReference, "Payment" + next, rejection ?? "Funds held.", now), CancellationToken.None);
            return new SubmissionResult(rejection is null ? SubmissionKind.Created : SubmissionKind.Rejected, ToSnapshot(payment.Id), rejection);
        }, cancellationToken);

    public Task<(Snapshot Payment, bool Applied)> MoveAsync(
        Guid paymentId, PaymentState target, string reason, string? billerReference, CancellationToken cancellationToken) =>
        Gated<(Snapshot, bool)>(async () =>
        {
            var payment = GetRecord(paymentId);
            var from = Enum.Parse<PaymentState>(payment.State);
            if (PaymentRules.IsFinal(from) || from == target)
                return (ToSnapshot(paymentId), false);
            if (!PaymentStatePolicy.CanTransition(from, target))
                throw new InvalidPaymentTransitionException(from, target);

            var now = DateTime.UtcNow;
            var extra = _extras[paymentId];
            var payerAccountId = payment.InitiatingAgentAccountId ?? payment.CustomerAccountId;
            OperationResult<WalletBalance>? money = null;
            if (target == PaymentState.Completed)
            {
                money = await FinalizeHoldAtomicAsync(new FinalizeHoldRequest(payerAccountId, extra.AgentUserId,
                    paymentId, payment.PaymentReference, payment.PrincipalAmount, payment.FeeAmount, payment.AgentCommissionAmount),
                    RequestActor.System, now, CancellationToken.None);
            }
            else if (target == PaymentState.Failed)
            {
                money = await ReleaseHoldAtomicAsync(new ReleaseHoldRequest(payerAccountId, paymentId,
                    payment.PaymentReference, payment.TotalAmount, reason), RequestActor.System, now, CancellationToken.None);
            }

            if (money is { IsSuccess: false })
                throw new InvalidOperationException(money.ErrorMessage);

            payment = payment with
            {
                State = target.ToString(),
                BillerReference = billerReference ?? payment.BillerReference,
                FailureReason = target is PaymentState.Failed or PaymentState.Unknown ? reason : null
            };
            Save(payment, from, target, reason);
            if (target == PaymentState.Failed)
                Save(payment with { State = nameof(PaymentState.Refunded) }, target, PaymentState.Refunded, "Held money returned to the wallet.");
            if (PaymentRules.IsFinal(target))
                extra.NextQueryAt = null;
            await InsertAuditRecordAsync(PaymentAudit(payment.PaymentReference, "Payment" + target, reason, now), CancellationToken.None);
            return (ToSnapshot(paymentId), true);
        }, cancellationToken);

    public Task<Snapshot> GetAsync(Guid paymentId, CancellationToken cancellationToken) => Task.FromResult(ToSnapshot(paymentId));

    public Task<Snapshot?> FindByReferenceAsync(string reference, CancellationToken ct)
    {
        lock (_catalogLock)
        {
            var found = _payments.Values.FirstOrDefault(p => p.PaymentReference == reference && _extras.ContainsKey(p.Id));
            return Task.FromResult(found is null ? null : ToSnapshot(found.Id));
        }
    }

    public Task<bool> HasActivePromotionAsync(Guid billerId, DateTime nowUtc, CancellationToken ct)
    {
        lock (_catalogLock)
        {
            return Task.FromResult(_promotions.Any(p => p.BillerId == billerId && p.IsActive && p.StartDateUtc <= nowUtc && p.EndDateUtc >= nowUtc));
        }
    }

    public Task<IReadOnlyList<UnknownPayment>> GetDueAsync(DateTimeOffset now, int limit, CancellationToken ct)
    {
        lock (_catalogLock)
        {
            return Task.FromResult<IReadOnlyList<UnknownPayment>>(_extras
                .Where(e => e.Value.NextQueryAt <= now)
                .Select(e => (Payment: _payments[e.Key], e.Value.QueryAttempts))
                .Take(limit)
                .Select(x => new UnknownPayment(x.Payment.PaymentReference, x.Payment.BillerCode, x.QueryAttempts))
                .ToList());
        }
    }

    public async Task ScheduleNextAsync(string reference, int attemptsDone, DateTimeOffset? nextQueryAt, CancellationToken ct)
    {
        var payment = await FindByReferenceAsync(reference, ct);
        if (payment is null)
            return;
        var extra = _extras[payment.Id];
        extra.QueryAttempts = attemptsDone;
        extra.NextQueryAt = PaymentRules.IsFinal(payment.State) ? null : nextQueryAt;
        // Out of retries while still waiting for a callback: hand it to reconciliation as Unknown.
        if (nextQueryAt is null && payment.State == PaymentState.SentToBiller)
            await MoveAsync(payment.Id, PaymentState.Unknown, "No answer after all re-queries.", null, ct);
    }

    public Task RecordAsync(CallbackRecord record, CancellationToken ct)
    {
        lock (_catalogLock)
        {
            var payment = _payments.Values.First(p => p.PaymentReference == record.PaymentReference);
            var number = _paymentAttempts.Count(a => a.PaymentId == payment.Id) + 1;
            _paymentAttempts.Add((payment.Id, new PaymentAttemptDto(Guid.NewGuid(), number, "Callback", record.Payload, null,
                record.Result, record.IsDuplicate, record.ReceivedAt.UtcDateTime)));
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<DaySnapshot>> GetForDayAsync(string billerCode, DateOnly date, CancellationToken ct)
    {
        lock (_catalogLock)
        {
            return Task.FromResult<IReadOnlyList<DaySnapshot>>(_payments.Values
                .Where(p => string.Equals(p.BillerCode, billerCode, StringComparison.OrdinalIgnoreCase)
                    && DateOnly.FromDateTime(p.CreatedAtUtc) == date)
                .Select(p => new DaySnapshot(p.PaymentReference, p.BillerCode, p.State, p.PrincipalAmount, p.BillerReference))
                .ToList());
        }
    }

    public Task SaveAsync(ReconciliationReport report, CancellationToken ct)
    {
        lock (_catalogLock)
        {
            _reports[report.Date] = report;
            foreach (var item in report.Items.Where(i => i.NeedsReview && i.PaymentReference is not null))
            {
                var payment = _payments.Values.FirstOrDefault(p => p.PaymentReference == item.PaymentReference);
                if (payment is not null)
                    _payments[payment.Id] = payment with { IsReconciliationFlagged = true, ReconciliationNote = item.Result };
            }
        }

        return Task.CompletedTask;
    }

    public Task<ReconciliationReport?> GetAsync(DateOnly date, CancellationToken ct)
    {
        lock (_catalogLock)
        {
            return Task.FromResult(_reports.GetValueOrDefault(date));
        }
    }

    public Task<bool> MarkReviewedAsync(Guid itemId, string reviewer, DateTimeOffset at, CancellationToken ct)
    {
        lock (_catalogLock)
        {
            foreach (var (date, report) in _reports)
            {
                if (!report.Items.Any(i => i.Id == itemId))
                    continue;
                var items = report.Items.Select(i => i.Id == itemId ? i with { IsReviewed = true, ReviewedBy = reviewer, ReviewedAt = at } : i).ToList();
                _reports[date] = report with { Items = items };
                return Task.FromResult(true);
            }
        }

        return Task.FromResult(false);
    }

    private void BillerCatalog_Service(Guid serviceId, out Modules.BillerCatalog.BillerServiceItem service, out Modules.BillerCatalog.Biller biller)
    {
        lock (_catalogLock)
        {
            service = _services[serviceId];
            biller = _billers[service.BillerId];
        }
    }

    private PaymentSummaryRecord GetRecord(Guid id)
    {
        lock (_catalogLock)
        {
            return _payments[id];
        }
    }

    private Snapshot ToSnapshot(Guid id)
    {
        var p = GetRecord(id);
        return new Snapshot(p.Id, p.PaymentReference, Enum.Parse<PaymentState>(p.State), p.PrincipalAmount, p.FeeAmount,
            p.TotalAmount, _extras[id].Input, p.ServiceId, p.BillerCode, p.BillerReference, p.FailureReason, p.CustomerAccountId);
    }

    private void Save(PaymentSummaryRecord payment, PaymentState? from, PaymentState to, string reason)
    {
        lock (_catalogLock)
        {
            _payments[payment.Id] = payment with { UpdatedAtUtc = DateTime.UtcNow };
            _transitions.Add((payment.Id, new PaymentStateTransitionDto(Guid.NewGuid(), from?.ToString(), to.ToString(), reason, DateTime.UtcNow)));
        }
    }

    private static string Mask(string inputJson) => MaskingHelper.MaskIdentifier(
        System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(inputJson)?.Values.FirstOrDefault());

    private static Modules.Audit.AuditRecord PaymentAudit(string reference, string action, string reason, DateTime now) => new()
    {
        Id = Guid.NewGuid(),
        ActorType = "System",
        Action = action,
        EntityType = "Payment",
        EntityId = reference,
        Reason = reason,
        OccurredAtUtc = now
    };
}
