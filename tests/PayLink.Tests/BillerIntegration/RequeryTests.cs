using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Ports;
using PayLink.Api.BillerIntegration.Requery;

namespace PayLink.Tests.BillerIntegration;

public class RetryPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Default_IsOneFiveAndFifteenMinutes()
    {
        var policy = RetryPolicy.Default;

        Assert.Equal(3, policy.MaxAttempts);
        Assert.Equal(Now.AddMinutes(1), policy.FirstQueryAt(Now));
        Assert.Equal(Now.AddMinutes(5), policy.NextQueryAt(1, Now));
        Assert.Equal(Now.AddMinutes(15), policy.NextQueryAt(2, Now));
        Assert.Null(policy.NextQueryAt(3, Now)); // attempts used up: wait for reconciliation
    }

    [Fact]
    public void Empty_OrNonPositiveDelays_AreRejected()
    {
        Assert.Throws<ArgumentException>(() => new RetryPolicy([]));
        Assert.Throws<ArgumentException>(() => new RetryPolicy([TimeSpan.FromMinutes(1), TimeSpan.Zero]));
    }

    [Fact]
    public void FromConfiguration_ReadsTheDelays_OrFallsBackToTheDefault()
    {
        var configured = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DelaysMinutes:0"] = "2",
            ["DelaysMinutes:1"] = "0.5"
        }).Build();

        var policy = RetryPolicy.FromConfiguration(configured);

        Assert.Equal(2, policy.MaxAttempts);
        Assert.Equal(Now.AddMinutes(2), policy.FirstQueryAt(Now));
        Assert.Equal(Now.AddSeconds(30), policy.NextQueryAt(1, Now));
        Assert.Equal(3, RetryPolicy.FromConfiguration(new ConfigurationBuilder().Build()).MaxAttempts);
    }
}

public class RequeryTests
{
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero));
    private readonly InMemoryPaymentSystem _payments;
    private readonly Dictionary<string, Func<BillerPaymentResult>> _answers = new();
    private readonly FakeGateway _gateway;
    private readonly RequeryRunner _runner;

    public RequeryTests()
    {
        _payments = new InMemoryPaymentSystem(_clock, RetryPolicy.Default);
        _gateway = new FakeGateway(reference => _answers.TryGetValue(reference, out var answer) ? answer() : BillerPaymentResult.Unknown("NO_ANSWER"));
        var factory = new RequeryCommandFactory(_gateway, _payments, _payments, RetryPolicy.Default, _clock, NullLoggerFactory.Instance);
        _runner = new RequeryRunner(_payments, factory, _clock, NullLogger<RequeryRunner>.Instance);
    }

    private sealed class FakeGateway(Func<string, BillerPaymentResult> query) : IBillerGateway
    {
        public List<string> Queries { get; } = [];

        public Task<BillInquiryResult> InquireAsync(BillInquiryRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<BillerPaymentResult> PayAsync(BillerPaymentRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<BillerPaymentResult> QueryStatusAsync(string billerCode, string reference, CancellationToken ct = default)
        {
            Queries.Add(reference);
            return Task.FromResult(query(reference));
        }
    }

    private FakePayment Unknown(string reference, string biller = "ELECTROCO")
    {
        var payment = _payments.Add(reference, biller, 100m);
        _payments.MarkUnknown(reference);
        return payment;
    }

    // ---------- when a payment is asked about ----------

    [Fact]
    public async Task NothingHappens_BeforeTheFirstDelay()
    {
        Unknown("P1");

        _clock.Advance(TimeSpan.FromSeconds(59));

        Assert.Equal(0, await _runner.RunDueAsync(10, CancellationToken.None));
        Assert.Empty(_gateway.Queries);
    }

    [Fact]
    public async Task ConfirmedAnswer_CompletesThePayment_AndStopsAsking()
    {
        var payment = Unknown("P1");
        _answers["P1"] = () => BillerPaymentResult.Confirmed("EC-1");
        _clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(1, await _runner.RunDueAsync(10, CancellationToken.None));

        Assert.Equal(PaymentStatuses.Completed, payment.Status);
        Assert.Null(payment.NextQueryAt);
        var applied = Assert.Single(_payments.OutcomeLog);
        Assert.Equal(OutcomeSource.Requery, applied.Source);
        Assert.Equal(BillerOutcome.Confirmed, applied.Outcome);
    }

    [Fact]
    public async Task RefusedAnswer_FailsThePayment_WithTheReason()
    {
        var payment = Unknown("P1");
        _answers["P1"] = () => BillerPaymentResult.Refused("NO_CREDIT");
        _clock.Advance(TimeSpan.FromMinutes(1));

        await _runner.RunDueAsync(10, CancellationToken.None);

        Assert.Equal(PaymentStatuses.Failed, payment.Status);
        Assert.Equal("NO_CREDIT", payment.FailureReason);
        Assert.Null(payment.NextQueryAt);
    }

    [Theory]
    [InlineData(BillerOutcome.Unknown)]
    [InlineData(BillerOutcome.NotFound)]
    [InlineData(BillerOutcome.NotReached)]
    [InlineData(BillerOutcome.Pending)]
    public async Task NoFinalAnswer_StaysUnknown_AndIsAskedAgainAfterFiveMinutes(BillerOutcome outcome)
    {
        var payment = Unknown("P1");
        _answers["P1"] = () => new BillerPaymentResult(outcome);
        _clock.Advance(TimeSpan.FromMinutes(1));

        await _runner.RunDueAsync(10, CancellationToken.None);

        Assert.Equal(PaymentStatuses.Unknown, payment.Status);
        Assert.Equal(1, payment.QueryAttempts);
        Assert.Equal(_clock.Now.AddMinutes(5), payment.NextQueryAt);
        Assert.Empty(_payments.OutcomeLog); // nothing was applied
    }

    [Fact]
    public async Task TheSchedule_IsOneFiveThenFifteenMinutes_ThenItWaitsForReconciliation()
    {
        var payment = Unknown("P1");
        var asked = new List<TimeSpan>();
        var start = _clock.Now;

        for (var round = 0; round < 6; round++)
        {
            if (payment.NextQueryAt is not { } next) break;
            _clock.Now = next;
            await _runner.RunDueAsync(10, CancellationToken.None);
            asked.Add(_clock.Now - start);
        }

        Assert.Equal([TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(6), TimeSpan.FromMinutes(21)], asked.ToArray()); // 1, +5, +15
        Assert.Equal(3, _gateway.Queries.Count);
        Assert.Equal(3, payment.QueryAttempts);
        Assert.Null(payment.NextQueryAt);
        Assert.Equal(PaymentStatuses.Unknown, payment.Status); // waits for the nightly reconciliation

        _clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await _runner.RunDueAsync(10, CancellationToken.None)); // and is not asked again
    }

    [Fact]
    public async Task AnAnswerOnTheLastAttempt_StillCompletesThePayment()
    {
        var payment = Unknown("P1");
        _payments.Get("P1").QueryAttempts = 2;
        _payments.Get("P1").NextQueryAt = _clock.Now;
        _answers["P1"] = () => BillerPaymentResult.Confirmed("EC-1");

        await _runner.RunDueAsync(10, CancellationToken.None);

        Assert.Equal(PaymentStatuses.Completed, payment.Status);
    }

    // ---------- the runner ----------

    [Fact]
    public async Task OnlyDuePaymentsAreAskedAbout()
    {
        Unknown("DUE");
        Unknown("LATER");
        _payments.Get("LATER").NextQueryAt = _clock.Now.AddHours(1);
        _payments.Add("FINAL", "ELECTROCO", 10m, PaymentStatuses.Completed).NextQueryAt = _clock.Now; // final: never asked
        _clock.Advance(TimeSpan.FromMinutes(2));

        await _runner.RunDueAsync(10, CancellationToken.None);

        Assert.Equal(["DUE"], _gateway.Queries.ToArray());
    }

    [Fact]
    public async Task AWaitingCallbackPayment_IsAskedAbout_Too()
    {
        var payment = _payments.Add("P1", "TOPUPNET", 50m); // SentToBiller, accepted, no callback yet
        payment.NextQueryAt = _clock.Now.AddMinutes(1);
        _answers["P1"] = () => BillerPaymentResult.Confirmed("TN-1");
        _clock.Advance(TimeSpan.FromMinutes(1));

        await _runner.RunDueAsync(10, CancellationToken.None);

        Assert.Equal(PaymentStatuses.Completed, payment.Status);
    }

    [Fact]
    public async Task TopUpNetPendingAfterAllThreeRequeries_BecomesUnknownAndKeepsTheReconciliationPath()
    {
        var payment = _payments.Add("TOPUP-PENDING", "TOPUPNET", 50m); // accepted; callback did not arrive
        payment.NextQueryAt = _clock.Now.AddMinutes(1);
        _answers["TOPUP-PENDING"] = () => new BillerPaymentResult(BillerOutcome.Pending);

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            Assert.NotNull(payment.NextQueryAt);
            _clock.Now = payment.NextQueryAt!.Value;
            Assert.Equal(1, await _runner.RunDueAsync(10, CancellationToken.None));
            Assert.Equal(attempt, payment.QueryAttempts);
        }

        Assert.Equal(3, _gateway.Queries.Count);
        Assert.Equal(PaymentStatuses.Unknown, payment.Status);
        Assert.Null(payment.NextQueryAt);
        Assert.Equal("No answer after all re-queries.", payment.FailureReason);
        Assert.Empty(_payments.OutcomeLog); // pending is not a refusal; the wallet hold must not be released
    }

    [Fact]
    public async Task OneFailingCommand_DoesNotStopTheOthers()
    {
        Unknown("BAD");
        Unknown("GOOD");
        _answers["BAD"] = () => throw new InvalidOperationException("boom");
        _answers["GOOD"] = () => BillerPaymentResult.Confirmed("EC-1");
        _clock.Advance(TimeSpan.FromMinutes(1));

        var succeeded = await _runner.RunDueAsync(10, CancellationToken.None);

        Assert.Equal(1, succeeded);
        Assert.Equal(PaymentStatuses.Completed, _payments.Get("GOOD").Status);
        Assert.NotNull(_payments.Get("BAD").NextQueryAt); // still due: tried again on the next poll
        Assert.Equal(0, _payments.Get("BAD").QueryAttempts);
    }

    [Fact]
    public async Task TheBatchSizeLimitsTheWorkOfOnePoll()
    {
        Unknown("P1");
        Unknown("P2");
        Unknown("P3");
        _clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(2, await _runner.RunDueAsync(2, CancellationToken.None));
        Assert.Equal(1, await _runner.RunDueAsync(2, CancellationToken.None)); // the third one: the other two moved on
    }

    [Fact]
    public async Task APaymentThatBecameFinalMeanwhile_IsLeftAlone()
    {
        var payment = Unknown("P1");
        _answers["P1"] = () => BillerPaymentResult.Confirmed("EC-1");
        var command = new RequeryCommandFactory(_gateway, _payments, _payments, RetryPolicy.Default, _clock, NullLoggerFactory.Instance)
            .Create(new UnknownPayment("P1", "ELECTROCO", 0));

        payment.Status = PaymentStatuses.Failed; // e.g. reconciliation got there first
        await command.ExecuteAsync(CancellationToken.None);

        Assert.Equal(PaymentStatuses.Failed, payment.Status);
        Assert.Equal(OutcomeApplication.AlreadyFinal, Assert.Single(_payments.OutcomeLog).Applied);
        Assert.Null(payment.NextQueryAt);
    }

    [Fact]
    public async Task ACancelledPoll_StopsInsteadOfBeingSwallowed()
    {
        Unknown("P1");
        _clock.Advance(TimeSpan.FromMinutes(1));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _runner.RunDueAsync(10, cts.Token));
    }
}
