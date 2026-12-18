using Microsoft.Extensions.Logging.Abstractions;
using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Ports;
using PayLink.Api.BillerIntegration.Requery;
using PayLink.Api.Payments;
using PayLink.Api.Persistence;
using PayLink.Api.Shared;

namespace PayLink.Tests;

/// <summary>Payment Processing, wallet ledger and Biller Integration wired together.</summary>
public sealed class PaymentIntegrationTests
{
    private static readonly Guid Customer = PayLinkTestContext.DemoCustomerAccountId;
    private static readonly Guid Electricity = Guid.Parse("33333333-3333-3333-3333-333333333301");
    private readonly InMemoryPayLinkStore _store = new();
    private readonly FakeGateway _billers = new();

    private sealed class FakeGateway : IBillerGateway
    {
        public BillerPaymentResult Result { get; set; } = BillerPaymentResult.Confirmed("B-1");
        public int Calls;

        public Task<BillInquiryResult> InquireAsync(BillInquiryRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<BillerPaymentResult> PayAsync(BillerPaymentRequest request, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(Result);
        }

        public Task<BillerPaymentResult> QueryStatusAsync(string billerCode, string reference, CancellationToken ct = default) =>
            Task.FromResult(Result);
    }

    private PaymentProcessingService Service() => new(_store, _billers, _store, RetryPolicy.Default, TimeProvider.System,
        PayLinkFraudChecks.CreateDefaultChain(), NullLogger<PaymentProcessingService>.Instance);

    private static PaymentCommand Command(string key, decimal amount = 350m) => new(Customer, null, Electricity, "ELECTROCO",
        key, $"hash-{amount}", """{"meter_number":"123456"}""", amount, 2.50m, 0);

    private async Task TopUpAsync(decimal amount) => await _store.CreditTopUpAtomicAsync(Customer,
        Api.Modules.AccountsAndWallet.LedgerEntryType.TopUpCard, amount, null, "TopUp", "test", null,
        RequestActor.System, DateTime.UtcNow);

    private async Task AssertWalletAsync(decimal available, decimal held)
    {
        var balance = (await _store.GetWalletBalanceAsync(Customer))!;
        Assert.Equal(available, balance.AvailableBalance);
        Assert.Equal(held, balance.HeldBalance);
    }

    private static readonly Guid Agent = PayLinkTestContext.DemoAgentAccountId;
    private static readonly Guid AgentUser = PayLinkTestContext.DemoAgentUserId;

    private static PaymentCommand AgentCommand(string key, decimal amount = 350m, decimal commission = 1m) => new(Customer, Agent, Electricity, "ELECTROCO",
        key, $"agent-hash-{amount}", """{"meter_number":"123456"}""", amount, 2.50m, commission);

    private async Task TopUpAgentAsync(decimal amount) => await _store.CreditTopUpAtomicAsync(Agent,
        Api.Modules.AccountsAndWallet.LedgerEntryType.TopUpCard, amount, null, "TopUp", "test", null,
        RequestActor.System, DateTime.UtcNow);

    private async Task AssertAgentWalletAsync(decimal available, decimal held)
    {
        var balance = (await _store.GetWalletBalanceAsync(Agent))!;
        Assert.Equal(available, balance.AvailableBalance);
        Assert.Equal(held, balance.HeldBalance);
    }

    [Fact]
    public async Task AgentPayment_IsChargedToTheAgentWallet_NotTheCustomer()
    {
        await TopUpAsync(1000m);
        await TopUpAgentAsync(1000m);

        var payment = await Service().ProcessAsync(AgentCommand("agent-1"));

        Assert.Equal(PaymentState.Completed, payment.State);
        await AssertWalletAsync(1000m, 0m);            // customer untouched
        await AssertAgentWalletAsync(647.50m + 1m, 0m); // 352.50 charged, 1.00 commission earned
    }

    [Fact]
    public async Task AgentPayment_WithEmptyAgentWallet_IsRejected_EvenIfTheCustomerHasMoney()
    {
        await TopUpAsync(1000m);

        var payment = await Service().ProcessAsync(AgentCommand("agent-2"));

        Assert.Equal(PaymentState.Rejected, payment.State);
        await AssertWalletAsync(1000m, 0m);
        await AssertAgentWalletAsync(0m, 0m);
    }

    [Fact]
    public async Task AgentPayment_Refusal_ReleasesTheHoldOnTheAgentWallet()
    {
        await TopUpAgentAsync(1000m);
        _billers.Result = BillerPaymentResult.Refused("E42", "Above the bill amount.");

        var payment = await Service().ProcessAsync(AgentCommand("agent-3"));

        Assert.Equal(PaymentState.Refunded, payment.State);
        await AssertAgentWalletAsync(1000m, 0m);
        await AssertWalletAsync(0m, 0m);
    }

    [Fact]
    public async Task HardCase1_SameRequestTwice_ChargesOnce()
    {
        await TopUpAsync(1000m);
        var first = await Service().ProcessAsync(Command("k1"));
        var second = await Service().ProcessAsync(Command("k1"));

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, _billers.Calls);
        await AssertWalletAsync(647.50m, 0m);
        await Assert.ThrowsAsync<IdempotencyConflictException>(() => Service().ProcessAsync(Command("k1", 100m)));
    }

    [Fact]
    public async Task HardCase2_Timeout_IsUnknownAndKeepsTheHold()
    {
        await TopUpAsync(1000m);
        _billers.Result = BillerPaymentResult.Unknown("TIMEOUT");

        var payment = await Service().ProcessAsync(Command("k1"));

        Assert.Equal(PaymentState.Unknown, payment.State);
        await AssertWalletAsync(647.50m, 352.50m);
        Assert.Single(await _store.GetDueAsync(DateTimeOffset.UtcNow.AddMinutes(2), 10, default));
    }

    [Fact]
    public async Task HardCase3_Refusal_ReleasesTheHold()
    {
        await TopUpAsync(1000m);
        _billers.Result = BillerPaymentResult.Refused("E42", "Above the bill amount.");

        var payment = await Service().ProcessAsync(Command("k1"));

        Assert.Equal(PaymentState.Refunded, payment.State);
        await AssertWalletAsync(1000m, 0m);
    }

    [Fact]
    public async Task HardCase4_TwoPaymentsAtOnce_OnlyOneSucceeds()
    {
        await TopUpAsync(400m);

        var results = await Task.WhenAll(Service().ProcessAsync(Command("a")), Service().ProcessAsync(Command("b")));

        Assert.Single(results, r => r.State == PaymentState.Completed);
        Assert.Single(results, r => r.State == PaymentState.Rejected);
        await AssertWalletAsync(47.50m, 0m);
    }

    [Fact]
    public async Task HardCase6_SecondSuccessAnswer_IsIgnored()
    {
        await TopUpAsync(1000m);
        _billers.Result = BillerPaymentResult.Pending("T-1");
        var payment = await Service().ProcessAsync(Command("k1"));
        var handler = new PaymentOutcomeHandler(_store);
        var success = BillerPaymentResult.Confirmed("T-1");

        Assert.Equal(PaymentState.SentToBiller, payment.State);
        Assert.Equal(OutcomeApplication.Applied, await handler.ApplyAsync(payment.PaymentReference, success, OutcomeSource.Callback, default));
        Assert.Equal(OutcomeApplication.AlreadyFinal, await handler.ApplyAsync(payment.PaymentReference, success, OutcomeSource.Callback, default));
        await AssertWalletAsync(647.50m, 0m);
    }

    [Fact]
    public async Task SixthPaymentInAMinute_IsRejected()
    {
        await TopUpAsync(1000m);
        for (var i = 0; i < 5; i++)
            Assert.Equal(PaymentState.Completed, (await Service().ProcessAsync(Command($"k{i}", 10m))).State);

        var sixth = await Service().ProcessAsync(Command("k5", 10m));

        Assert.Equal(PaymentState.Rejected, sixth.State);
    }
}
