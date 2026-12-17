using Microsoft.Extensions.Logging.Abstractions;
using PayLink.Api.BillerIntegration.Configuration;
using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Gateway;

namespace PayLink.Tests.BillerIntegration;

public class BillerGatewayTests
{
    private static readonly IReadOnlyDictionary<string, string> Fields = new Dictionary<string, string>();

    private static BillerGateway Gateway(IBillerRegistry registry, params IBillerAdapter[] adapters) =>
        new(new BillerAdapterFactory(adapters), registry, NullLogger<BillerGateway>.Instance);

    private static BillerPaymentRequest Pay(string code) => new("PL-1", code, 100m, Fields);

    private static Task<BillerPaymentResult> NeverAnswers(CancellationToken ct) =>
        Task.Delay(TimeSpan.FromSeconds(30), ct).ContinueWith<BillerPaymentResult>(_ => throw new InvalidOperationException(), ct);

    // ---------- hard case #2: the biller is too slow ----------

    [Fact]
    public async Task Pay_BillerTooSlow_IsUnknown_NotAnException()
    {
        var gateway = Gateway(TestRegistry.With(0.2, "SLOWCO"), new FakeAdapter("SLOWCO", pay: NeverAnswers));

        var result = await gateway.PayAsync(Pay("SLOWCO"));

        Assert.Equal(BillerOutcome.Unknown, result.Outcome);
        Assert.Equal("TIMEOUT", result.ErrorCode);
    }

    [Fact]
    public async Task Pay_AnswerWithinTimeout_IsPassedThrough()
    {
        var gateway = Gateway(TestRegistry.With(5, "FASTCO"),
            new FakeAdapter("FASTCO", pay: _ => Task.FromResult(BillerPaymentResult.Refused("NO_FUNDS", "x"))));

        var result = await gateway.PayAsync(Pay("FASTCO"));

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Equal("NO_FUNDS", result.ErrorCode);
    }

    [Fact]
    public async Task Pay_CallerCancels_IsNotMistakenForATimeout()
    {
        var gateway = Gateway(TestRegistry.With(30, "SLOWCO"), new FakeAdapter("SLOWCO", pay: NeverAnswers));
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(100);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gateway.PayAsync(Pay("SLOWCO"), cts.Token));
    }

    // ---------- failures become outcomes ----------

    [Fact]
    public async Task Pay_ConnectionRefused_IsNotReached()
    {
        var gateway = Gateway(TestRegistry.With(5, "DOWNCO"), new FakeAdapter("DOWNCO",
            pay: _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "refused")));

        Assert.Equal(BillerOutcome.NotReached, (await gateway.PayAsync(Pay("DOWNCO"))).Outcome);
    }

    [Fact]
    public async Task Pay_AnyOtherException_IsUnknown_BecauseTheBillerMayHaveProcessedIt()
    {
        var gateway = Gateway(TestRegistry.With(5, "ODDCO"), new FakeAdapter("ODDCO",
            pay: _ => throw new HttpRequestException(HttpRequestError.ResponseEnded, "connection closed mid-response")));

        Assert.Equal(BillerOutcome.Unknown, (await gateway.PayAsync(Pay("ODDCO"))).Outcome);
    }

    [Fact]
    public async Task Inquire_Timeout_IsUnavailable()
    {
        var gateway = Gateway(TestRegistry.With(0.2, "SLOWCO"), new FakeAdapter("SLOWCO",
            inquire: ct => Task.Delay(TimeSpan.FromSeconds(30), ct).ContinueWith<BillInquiryResult>(_ => throw new InvalidOperationException(), ct)));

        var result = await gateway.InquireAsync(new BillInquiryRequest("SLOWCO", Fields));

        Assert.Equal(InquiryStatus.Unavailable, result.Status);
    }

    [Fact]
    public async Task Inquire_Exception_IsUnavailable()
    {
        var gateway = Gateway(TestRegistry.With(5, "DOWNCO"), new FakeAdapter("DOWNCO",
            inquire: _ => throw new HttpRequestException("boom")));

        Assert.Equal(InquiryStatus.Unavailable, (await gateway.InquireAsync(new BillInquiryRequest("DOWNCO", Fields))).Status);
    }

    [Fact]
    public async Task QueryStatus_CouldNotAsk_IsUnknown()
    {
        var gateway = Gateway(TestRegistry.With(5, "DOWNCO"), new FakeAdapter("DOWNCO",
            query: _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "refused")));

        Assert.Equal(BillerOutcome.Unknown, (await gateway.QueryStatusAsync("DOWNCO", "PL-1")).Outcome);
    }

    [Fact]
    public async Task QueryStatus_PassesTheAnswerThrough()
    {
        var gateway = Gateway(TestRegistry.With(5, "OKCO"),
            new FakeAdapter("OKCO", query: _ => Task.FromResult(BillerPaymentResult.NotFound())));

        Assert.Equal(BillerOutcome.NotFound, (await gateway.QueryStatusAsync("OKCO", "PL-1")).Outcome);
    }

    // ---------- routing ----------

    [Fact]
    public async Task UnknownBiller_IsASetupError_NotAnOutcome()
    {
        var gateway = Gateway(TestRegistry.With(5, "OKCO"), new FakeAdapter("OKCO"));

        await Assert.ThrowsAsync<UnknownBillerException>(() => gateway.PayAsync(Pay("NOPE")));
    }

    [Fact]
    public async Task OneBillerDown_DoesNotStopAnother_US27()
    {
        var down = new FakeAdapter("AQUACO", pay: _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "refused"));
        var up = new FakeAdapter("ELECTROCO");
        var gateway = Gateway(TestRegistry.With(5, "AQUACO", "ELECTROCO"), down, up);

        Assert.Equal(BillerOutcome.NotReached, (await gateway.PayAsync(Pay("AQUACO"))).Outcome);
        Assert.Equal(BillerOutcome.Confirmed, (await gateway.PayAsync(Pay("ELECTROCO"))).Outcome);
        Assert.Equal(1, down.PayCalls);
        Assert.Equal(1, up.PayCalls);
    }

    [Fact]
    public async Task NewBiller_NeedsOnlyAnAdapterAndConfiguration_HardCase8()
    {
        // Nothing in the gateway or the factory knows "NEWPAY": one adapter class + one configuration section is enough.
        var newBiller = new FakeAdapter("NEWPAY", pay: _ => Task.FromResult(BillerPaymentResult.Confirmed("NP-1")));
        var gateway = Gateway(TestRegistry.With(5, "NEWPAY"), newBiller);

        var result = await gateway.PayAsync(Pay("NEWPAY"));

        Assert.Equal(BillerOutcome.Confirmed, result.Outcome);
        Assert.Equal("NP-1", result.BillerReference);
    }
}
