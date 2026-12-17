using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using PayLink.Api.BillerIntegration.Adapters.TopUpNet;
using PayLink.Api.BillerIntegration.Callbacks;
using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Ports;

namespace PayLink.Tests.BillerIntegration;

public class BillerCallbackServiceTests
{
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero));
    private readonly InMemoryPaymentSystem _payments;
    private readonly BillerCallbackService _service;

    public BillerCallbackServiceTests()
    {
        _payments = new InMemoryPaymentSystem(_clock);
        _service = new BillerCallbackService(_payments, _payments, _clock, NullLogger<BillerCallbackService>.Instance);
    }

    private Task<CallbackDisposition> Success(string reference) =>
        _service.ProcessAsync("TOPUPNET", reference, "TN-1", BillerPaymentResult.Confirmed("TN-1"), "{raw}", CancellationToken.None);

    [Fact]
    public async Task FirstSuccessCallback_CompletesThePayment_AndIsLogged()
    {
        _payments.Add("P1", "TOPUPNET", 50m);

        var disposition = await Success("P1");

        Assert.Equal(CallbackDisposition.Applied, disposition);
        Assert.Equal(PaymentStatuses.Completed, _payments.Get("P1").Status);
        var logged = Assert.Single(_payments.Callbacks);
        Assert.Equal("SUCCESS", logged.Result);
        Assert.False(logged.IsDuplicate);
        Assert.Equal("TN-1", logged.ExternalReference);
        Assert.Equal(_clock.Now, logged.ReceivedAt);
    }

    [Fact]
    public async Task SecondSuccessCallback_IsIgnoredAndLogged_HardCase6()
    {
        _payments.Add("P1", "TOPUPNET", 50m);

        await Success("P1");
        var second = await Success("P1");

        Assert.Equal(CallbackDisposition.Duplicate, second);
        Assert.Equal(PaymentStatuses.Completed, _payments.Get("P1").Status);
        Assert.Equal(1, _payments.OutcomeLog.Count(o => o.Applied == OutcomeApplication.Applied)); // completed once: one set of ledger entries
        Assert.Equal([false, true], _payments.Callbacks.Select(c => c.IsDuplicate).ToArray());
    }

    [Fact]
    public async Task FailedCallback_FailsThePayment_WithTheReason()
    {
        _payments.Add("P1", "TOPUPNET", 50m);

        var disposition = await _service.ProcessAsync("TOPUPNET", "P1", "TN-1",
            BillerPaymentResult.Refused("NO_CREDIT", "no credit"), "{raw}", CancellationToken.None);

        Assert.Equal(CallbackDisposition.Applied, disposition);
        Assert.Equal(PaymentStatuses.Failed, _payments.Get("P1").Status);
        Assert.Equal("NO_CREDIT", _payments.Get("P1").FailureReason);
        Assert.Equal("FAILED", Assert.Single(_payments.Callbacks).Result);
    }

    [Fact]
    public async Task LateCallback_ForAnUnknownPayment_CompletesIt()
    {
        _payments.Add("P1", "TOPUPNET", 50m, PaymentStatuses.Unknown);

        Assert.Equal(CallbackDisposition.Applied, await Success("P1"));
        Assert.Equal(PaymentStatuses.Completed, _payments.Get("P1").Status);
    }

    [Fact]
    public async Task CallbackAfterTheRequeryAlreadyCompletedIt_IsADuplicate()
    {
        _payments.Add("P1", "TOPUPNET", 50m, PaymentStatuses.Unknown);
        await _payments.ApplyAsync("P1", BillerPaymentResult.Confirmed("TN-1"), OutcomeSource.Requery, CancellationToken.None);

        Assert.Equal(CallbackDisposition.Duplicate, await Success("P1"));
    }

    [Fact]
    public async Task CallbackForAnUnknownReference_IsRejected_AndNothingIsStored()
    {
        var disposition = await Success("NOPE");

        Assert.Equal(CallbackDisposition.UnknownReference, disposition);
        Assert.Empty(_payments.Callbacks); // biller_callbacks.payment_id is required: it can only be logged
    }

    [Fact]
    public async Task CallbackForAFailedPayment_DoesNotChangeIt()
    {
        _payments.Add("P1", "TOPUPNET", 50m, PaymentStatuses.Failed);

        Assert.Equal(CallbackDisposition.Duplicate, await Success("P1"));
        Assert.Equal(PaymentStatuses.Failed, _payments.Get("P1").Status);
    }

    [Theory]
    [InlineData(BillerOutcome.Pending)]
    [InlineData(BillerOutcome.Unknown)]
    [InlineData(BillerOutcome.NotFound)]
    public async Task ACallbackMustCarryAFinalResult(BillerOutcome outcome)
    {
        _payments.Add("P1", "TOPUPNET", 50m);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.ProcessAsync("TOPUPNET", "P1", "TN-1", new BillerPaymentResult(outcome), "{raw}", CancellationToken.None));
    }

    [Fact]
    public async Task ManyConcurrentCallbacks_CompleteThePaymentExactlyOnce()
    {
        _payments.Add("P1", "TOPUPNET", 50m);

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Success("P1")));

        Assert.Equal(1, results.Count(r => r == CallbackDisposition.Applied));
        Assert.Equal(19, results.Count(r => r == CallbackDisposition.Duplicate));
        Assert.Equal(1, _payments.OutcomeLog.Count(o => o.Applied == OutcomeApplication.Applied));
        Assert.Equal(1, _payments.Callbacks.Count(c => !c.IsDuplicate));
    }
}

public class TopUpNetCallbackControllerTests
{
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero));
    private readonly InMemoryPaymentSystem _payments;
    private readonly TopUpNetCallbackController _controller;

    public TopUpNetCallbackControllerTests()
    {
        _payments = new InMemoryPaymentSystem(_clock);
        _controller = new TopUpNetCallbackController(
            new BillerCallbackService(_payments, _payments, _clock, NullLogger<BillerCallbackService>.Instance));
    }

    private Task<IActionResult> Receive(string reference, string status, string? reason = null, string topUpNetReference = "TN-1") =>
        _controller.Receive(new TopUpNetCallbackWire(reference, topUpNetReference, status, reason, null), CancellationToken.None);

    private static string Body(IActionResult result) => JsonSerializer.Serialize(((ObjectResult)result).Value);

    [Fact]
    public async Task Success_Returns200Applied_AndCompletesThePayment()
    {
        _payments.Add("P1", "TOPUPNET", 50m);

        var result = await Receive("P1", "SUCCESS");

        Assert.IsType<OkObjectResult>(result);
        Assert.Contains("applied", Body(result));
        Assert.Equal(PaymentStatuses.Completed, _payments.Get("P1").Status);
    }

    [Fact]
    public async Task SecondSuccess_Returns200DuplicateIgnored_SoTheBillerStopsRetrying()
    {
        _payments.Add("P1", "TOPUPNET", 50m);
        await Receive("P1", "SUCCESS");

        var result = await Receive("P1", "SUCCESS");

        Assert.IsType<OkObjectResult>(result);
        Assert.Contains("duplicate_ignored", Body(result));
    }

    [Fact]
    public async Task Failed_FailsThePayment_WithTheBillersReason()
    {
        _payments.Add("P1", "TOPUPNET", 50m);

        await Receive("P1", "FAILED", "NO_CREDIT");

        Assert.Equal(PaymentStatuses.Failed, _payments.Get("P1").Status);
        Assert.Equal("NO_CREDIT", _payments.Get("P1").FailureReason);
    }

    [Fact]
    public async Task UnknownReference_Returns404()
    {
        Assert.IsType<NotFoundObjectResult>(await Receive("NOPE", "SUCCESS"));
    }

    [Theory]
    [InlineData("MAYBE")]
    [InlineData("")]
    [InlineData("success")] // exact values only
    public async Task InvalidStatus_Returns400_AndChangesNothing(string status)
    {
        _payments.Add("P1", "TOPUPNET", 50m);

        Assert.IsType<BadRequestObjectResult>(await Receive("P1", status));
        Assert.Equal(PaymentStatuses.SentToBiller, _payments.Get("P1").Status);
    }

    [Theory]
    [InlineData("", "TN-1")]
    [InlineData("P1", "")]
    public async Task MissingReferences_Return400(string reference, string topUpNetReference)
    {
        Assert.IsType<BadRequestObjectResult>(await Receive(reference, "SUCCESS", topUpNetReference: topUpNetReference));
    }
}
