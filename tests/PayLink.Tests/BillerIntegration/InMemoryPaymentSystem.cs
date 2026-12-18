using PayLink.Api.BillerIntegration.Callbacks;
using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Ports;
using PayLink.Api.BillerIntegration.Reconciliation;
using PayLink.Api.BillerIntegration.Requery;

namespace PayLink.Tests.BillerIntegration;

internal sealed class FakePayment
{
    public required string Reference { get; init; }
    public required string BillerCode { get; init; }
    public required decimal Amount { get; init; }
    public string Status { get; set; } = PaymentStatuses.SentToBiller;
    public string? BillerReference { get; set; }
    public string? FailureReason { get; set; }
    public int QueryAttempts { get; set; }
    public DateTimeOffset? NextQueryAt { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>
/// Stands in for Payment Processing and the data layer: implements every port of the Biller Integration module in memory.
/// It follows the contract in <see cref="IPaymentOutcomeHandler"/>: atomic and idempotent, final states never change.
/// </summary>
internal sealed class InMemoryPaymentSystem(TimeProvider clock, RetryPolicy? policy = null) :
    IPaymentOutcomeHandler, IUnknownPaymentStore, IBillerCallbackLog, IReconciliationPaymentReader, IReconciliationStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, FakePayment> _payments = new();
    private readonly Dictionary<DateOnly, ReconciliationReport> _reports = new();
    private readonly RetryPolicy _policy = policy ?? RetryPolicy.Default;

    public List<CallbackRecord> Callbacks { get; } = [];
    public List<(string Reference, BillerOutcome Outcome, OutcomeSource Source, OutcomeApplication Applied)> OutcomeLog { get; } = [];

    // ---------- test helpers ----------

    public FakePayment Add(string reference, string billerCode, decimal amount, string status = PaymentStatuses.SentToBiller)
    {
        var payment = new FakePayment { Reference = reference, BillerCode = billerCode, Amount = amount, Status = status, CreatedAt = clock.GetUtcNow() };
        lock (_gate) _payments[reference] = payment;
        return payment;
    }

    public FakePayment Get(string reference)
    {
        lock (_gate) return _payments[reference];
    }

    /// <summary>What Payment Processing does when a biller call ends in Unknown: state Unknown and the first re-query scheduled.</summary>
    public void MarkUnknown(string reference)
    {
        lock (_gate)
        {
            var payment = _payments[reference];
            payment.Status = PaymentStatuses.Unknown;
            payment.QueryAttempts = 0;
            payment.NextQueryAt = _policy.FirstQueryAt(clock.GetUtcNow());
        }
    }

    /// <summary>A minimal Payment Processing: sends the payment through the gateway and applies section 2.5.</summary>
    public async Task<BillerPaymentResult> ProcessAsync(IBillerGateway gateway, string reference, string billerCode, decimal amount, IReadOnlyDictionary<string, string> fields)
    {
        Add(reference, billerCode, amount);
        var result = await gateway.PayAsync(new BillerPaymentRequest(reference, billerCode, amount, fields));

        lock (_gate)
        {
            var payment = _payments[reference];
            switch (result.Outcome)
            {
                case BillerOutcome.Confirmed:
                    payment.Status = PaymentStatuses.Completed;
                    payment.BillerReference = result.BillerReference;
                    break;
                case BillerOutcome.Refused or BillerOutcome.NotReached:
                    payment.Status = PaymentStatuses.Failed;
                    payment.FailureReason = result.ErrorCode;
                    break;
                case BillerOutcome.Unknown:
                    payment.Status = PaymentStatuses.Unknown;
                    payment.NextQueryAt = _policy.FirstQueryAt(clock.GetUtcNow());
                    break;
                    // Pending: stays SentToBiller until the callback
            }
        }

        return result;
    }

    // ---------- IPaymentOutcomeHandler ----------

    public Task<OutcomeApplication> ApplyAsync(string paymentReference, BillerPaymentResult result, OutcomeSource source, CancellationToken ct)
    {
        lock (_gate)
        {
            OutcomeApplication applied;
            if (!_payments.TryGetValue(paymentReference, out var payment))
            {
                applied = OutcomeApplication.UnknownReference;
            }
            else if (payment.Status is not (PaymentStatuses.SentToBiller or PaymentStatuses.Unknown))
            {
                applied = OutcomeApplication.AlreadyFinal;
            }
            else
            {
                payment.Status = result.Outcome == BillerOutcome.Confirmed ? PaymentStatuses.Completed : PaymentStatuses.Failed;
                payment.BillerReference = result.BillerReference ?? payment.BillerReference;
                payment.FailureReason = result.Outcome == BillerOutcome.Refused ? result.ErrorCode : null;
                payment.NextQueryAt = null;
                applied = OutcomeApplication.Applied;
            }

            OutcomeLog.Add((paymentReference, result.Outcome, source, applied));
            return Task.FromResult(applied);
        }
    }

    // ---------- IUnknownPaymentStore ----------

    public Task<IReadOnlyList<UnknownPayment>> GetDueAsync(DateTimeOffset now, int limit, CancellationToken ct)
    {
        lock (_gate)
        {
            IReadOnlyList<UnknownPayment> due = _payments.Values
                .Where(p => p.Status is PaymentStatuses.Unknown or PaymentStatuses.SentToBiller && p.NextQueryAt is { } at && at <= now)
                .OrderBy(p => p.NextQueryAt)
                .Take(limit)
                .Select(p => new UnknownPayment(p.Reference, p.BillerCode, p.QueryAttempts))
                .ToList();
            return Task.FromResult(due);
        }
    }

    public Task ScheduleNextAsync(string reference, int attemptsDone, DateTimeOffset? nextQueryAt, CancellationToken ct)
    {
        lock (_gate)
        {
            var payment = _payments[reference];
            payment.QueryAttempts = attemptsDone;
            payment.NextQueryAt = nextQueryAt;
            if (nextQueryAt is null && payment.Status == PaymentStatuses.SentToBiller)
            {
                // Match production stores: an accepted callback payment with no final answer after all re-queries
                // becomes Unknown, not Failed, and remains eligible for reconciliation.
                payment.Status = PaymentStatuses.Unknown;
                payment.FailureReason = "No answer after all re-queries.";
            }
        }

        return Task.CompletedTask;
    }

    // ---------- IBillerCallbackLog ----------

    public Task RecordAsync(CallbackRecord record, CancellationToken ct)
    {
        lock (_gate) Callbacks.Add(record);
        return Task.CompletedTask;
    }

    // ---------- IReconciliationPaymentReader ----------

    public Task<IReadOnlyList<PaymentSnapshot>> GetForDayAsync(string billerCode, DateOnly date, CancellationToken ct)
    {
        lock (_gate)
        {
            IReadOnlyList<PaymentSnapshot> snapshots = _payments.Values
                .Where(p => p.BillerCode == billerCode && DateOnly.FromDateTime(p.CreatedAt.UtcDateTime) == date)
                .Select(p => new PaymentSnapshot(p.Reference, p.BillerCode, p.Status, p.Amount, p.BillerReference))
                .ToList();
            return Task.FromResult(snapshots);
        }
    }

    // ---------- IReconciliationStore ----------

    public Task SaveAsync(ReconciliationReport report, CancellationToken ct)
    {
        lock (_gate) _reports[report.Date] = report;
        return Task.CompletedTask;
    }

    public Task<ReconciliationReport?> GetAsync(DateOnly date, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult(_reports.GetValueOrDefault(date));
    }

    public Task<bool> MarkReviewedAsync(Guid itemId, string reviewer, DateTimeOffset at, CancellationToken ct)
    {
        lock (_gate)
        {
            foreach (var (date, report) in _reports)
            {
                var item = report.Items.FirstOrDefault(i => i.Id == itemId);
                if (item is null) continue;

                var reviewed = item with { IsReviewed = true, ReviewedBy = reviewer, ReviewedAt = at };
                _reports[date] = report with { Items = report.Items.Select(i => i.Id == itemId ? reviewed : i).ToList() };
                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }
    }
}
