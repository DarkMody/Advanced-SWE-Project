using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using PayLink.Api.BillerIntegration.Adapters.AquaCo;
using PayLink.Api.BillerIntegration.Adapters.TopUpNet;
using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Ports;
using PayLink.Api.BillerIntegration.Reconciliation;

namespace PayLink.Tests.BillerIntegration;

public class ReconciliationServiceTests
{
    private static readonly DateOnly Day = new(2026, 12, 13);
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero));
    private readonly InMemoryPaymentSystem _payments;
    private readonly Dictionary<string, FakeSource> _sources = new();

    public ReconciliationServiceTests() => _payments = new InMemoryPaymentSystem(_clock);

    private sealed class FakeSource(string code, Func<SettlementFile?> fetch) : ISettlementSource
    {
        public string BillerCode => code;

        public Task<SettlementFile?> FetchAsync(DateOnly date, CancellationToken ct) => Task.FromResult(fetch());
    }

    private void File(string biller, params SettlementEntry[] entries) =>
        _sources[biller] = new FakeSource(biller, () => new SettlementFile(biller, Day, $"{biller}.csv", entries));

    private static SettlementEntry Entry(string reference, decimal amount, string billerReference = "B-1") =>
        new(reference, billerReference, amount, new DateTimeOffset(2026, 12, 13, 9, 0, 0, TimeSpan.Zero));

    private Task<ReconciliationReport> Run() =>
        new ReconciliationService(_sources.Values, _payments, _payments, _payments, _clock, NullLogger<ReconciliationService>.Instance)
            .RunAsync(Day, CancellationToken.None);

    private static ReconciliationItem ItemFor(ReconciliationReport report, string reference) =>
        report.Items.Single(i => i.PaymentReference == reference);

    // ---------- in the biller's file ----------

    [Fact]
    public async Task CompletedPayment_InTheFile_WithTheSameAmount_IsMatched()
    {
        _payments.Add("P1", "ELECTROCO", 100m, PaymentStatuses.Completed);
        File("ELECTROCO", Entry("P1", 100.00m));

        var report = await Run();

        var item = ItemFor(report, "P1");
        Assert.Equal(ReconciliationResults.Matched, item.Result);
        Assert.False(item.NeedsReview);
        Assert.Equal(1, report.Matched);
        Assert.Equal(0, report.NeedsReview);
    }

    [Fact]
    public async Task DifferentAmount_IsFlagged_AndNeverAutoResolved()
    {
        _payments.Add("P1", "ELECTROCO", 100m, PaymentStatuses.Completed);
        _payments.Add("P2", "ELECTROCO", 100m, PaymentStatuses.Unknown); // even an Unknown one: money is involved
        File("ELECTROCO", Entry("P1", 90m), Entry("P2", 90m));

        var report = await Run();

        Assert.Equal(ReconciliationResults.AmountMismatch, ItemFor(report, "P1").Result);
        Assert.Equal(ReconciliationResults.AmountMismatch, ItemFor(report, "P2").Result);
        Assert.Equal(ReconciliationResolutions.None, ItemFor(report, "P2").Resolution);
        Assert.Equal(PaymentStatuses.Unknown, _payments.Get("P2").Status);
        Assert.Equal(2, report.NeedsReview);
        Assert.Equal(100m, ItemFor(report, "P1").PaylinkAmount);
        Assert.Equal(90m, ItemFor(report, "P1").SettlementAmount);
    }

    [Fact]
    public async Task UnknownPayment_InTheFile_IsCompleted()
    {
        _payments.Add("P1", "ELECTROCO", 100m, PaymentStatuses.Unknown);
        File("ELECTROCO", Entry("P1", 100m, "EC-9"));

        var report = await Run();

        var item = ItemFor(report, "P1");
        Assert.Equal(ReconciliationResults.StatusMismatch, item.Result);
        Assert.Equal(ReconciliationResolutions.AutoCompleted, item.Resolution);
        Assert.False(item.NeedsReview);
        Assert.Equal(PaymentStatuses.Completed, _payments.Get("P1").Status);
        Assert.Equal("EC-9", _payments.Get("P1").BillerReference);
        var applied = Assert.Single(_payments.OutcomeLog);
        Assert.Equal(OutcomeSource.Reconciliation, applied.Source);
        Assert.Equal(BillerOutcome.Confirmed, applied.Outcome);
    }

    [Fact]
    public async Task PaymentFailedHereButSettledByTheBiller_IsFlagged_NotChanged()
    {
        // hard case #7
        _payments.Add("P1", "ELECTROCO", 100m, PaymentStatuses.Failed);
        File("ELECTROCO", Entry("P1", 100m));

        var report = await Run();

        var item = ItemFor(report, "P1");
        Assert.Equal(ReconciliationResults.StatusMismatch, item.Result);
        Assert.Equal(ReconciliationResolutions.None, item.Resolution);
        Assert.True(item.NeedsReview);
        Assert.Equal(PaymentStatuses.Failed, item.PaylinkStatus);
        Assert.Equal(PaymentStatuses.Failed, _payments.Get("P1").Status);
        Assert.Empty(_payments.OutcomeLog);
    }

    [Theory]
    [InlineData(PaymentStatuses.Rejected)]
    [InlineData(PaymentStatuses.Refunded)]
    [InlineData(PaymentStatuses.SentToBiller)]
    [InlineData(PaymentStatuses.FundsHeld)]
    public async Task OtherStates_InTheFile_AreFlagged_NotChanged(string status)
    {
        _payments.Add("P1", "ELECTROCO", 100m, status);
        File("ELECTROCO", Entry("P1", 100m));

        var report = await Run();

        Assert.Equal(ReconciliationResults.StatusMismatch, ItemFor(report, "P1").Result);
        Assert.True(ItemFor(report, "P1").NeedsReview);
        Assert.Equal(status, _payments.Get("P1").Status);
    }

    [Fact]
    public async Task PaymentInTheFile_ThatPayLinkDoesNotHave_IsFlagged()
    {
        File("TOPUPNET", Entry("GHOST", 15m, "TN-5"));

        var report = await Run();

        var item = report.Items.Single();
        Assert.Equal(ReconciliationResults.MissingInPayLink, item.Result);
        Assert.Equal("GHOST", item.PaymentReference);
        Assert.Null(item.PaylinkStatus);
        Assert.True(item.NeedsReview);
    }

    [Fact]
    public async Task APaymentListedTwice_IsCountedOnce()
    {
        _payments.Add("P1", "ELECTROCO", 100m, PaymentStatuses.Completed);
        File("ELECTROCO", Entry("P1", 100m), Entry("P1", 100m));

        Assert.Single((await Run()).Items);
    }

    // ---------- not in the biller's file ----------

    [Fact]
    public async Task UnknownPayment_NotInTheFile_IsFailed()
    {
        _payments.Add("P1", "ELECTROCO", 100m, PaymentStatuses.Unknown);
        File("ELECTROCO");

        var report = await Run();

        var item = ItemFor(report, "P1");
        Assert.Equal(ReconciliationResults.MissingInSettlement, item.Result);
        Assert.Equal(ReconciliationResolutions.AutoFailed, item.Resolution);
        Assert.False(item.NeedsReview);
        Assert.Equal(PaymentStatuses.Failed, _payments.Get("P1").Status);
        Assert.Equal("NOT_IN_SETTLEMENT", _payments.Get("P1").FailureReason);
    }

    [Theory]
    [InlineData(PaymentStatuses.Completed)]
    [InlineData(PaymentStatuses.SentToBiller)]
    public async Task CompletedOrInFlight_NotInTheFile_IsFlagged_NotChanged(string status)
    {
        _payments.Add("P1", "TOPUPNET", 10m, status);
        File("TOPUPNET");

        var report = await Run();

        Assert.Equal(ReconciliationResults.MissingInSettlement, ItemFor(report, "P1").Result);
        Assert.True(ItemFor(report, "P1").NeedsReview);
        Assert.Equal(status, _payments.Get("P1").Status);
    }

    [Theory]
    [InlineData(PaymentStatuses.Failed)]
    [InlineData(PaymentStatuses.Rejected)]
    [InlineData(PaymentStatuses.Refunded)]
    public async Task FailedRejectedOrRefunded_NotInTheFile_IsCorrectlyAbsent(string status)
    {
        _payments.Add("P1", "ELECTROCO", 100m, status);
        File("ELECTROCO");

        Assert.Empty((await Run()).Items);
    }

    // ---------- billers and days ----------

    [Fact]
    public async Task ABillerWithoutAFile_IsReported_AndItsPaymentsAreNeverChanged()
    {
        _payments.Add("P1", "AQUACO", 100m, PaymentStatuses.Unknown);
        _sources["AQUACO"] = new FakeSource("AQUACO", () => null);

        var report = await Run();

        var summary = Assert.Single(report.Billers);
        Assert.False(summary.FileReceived);
        Assert.Equal("NO_FILE", summary.Error);
        Assert.Empty(report.Items);
        Assert.Equal(PaymentStatuses.Unknown, _payments.Get("P1").Status); // an absent file must not fail payments
    }

    [Fact]
    public async Task AFileThatCannotBeFetchedOrRead_IsReported_AndTheOtherBillersStillRun()
    {
        _payments.Add("P1", "AQUACO", 100m, PaymentStatuses.Unknown);
        _payments.Add("P2", "ELECTROCO", 100m, PaymentStatuses.Completed);
        _sources["AQUACO"] = new FakeSource("AQUACO", () => throw new FormatException("bad row"));
        File("ELECTROCO", Entry("P2", 100m));

        var report = await Run();

        var broken = report.Billers.Single(b => b.BillerCode == "AQUACO");
        Assert.False(broken.FileReceived);
        Assert.Contains("SETTLEMENT_FETCH_FAILED", broken.Error);
        Assert.Equal(PaymentStatuses.Unknown, _payments.Get("P1").Status);
        Assert.Equal(ReconciliationResults.Matched, ItemFor(report, "P2").Result);
    }

    [Fact]
    public async Task OnlyThePaymentsOfTheDayAndTheBillerAreCompared()
    {
        _payments.Add("TODAY", "ELECTROCO", 100m, PaymentStatuses.Completed);
        _payments.Add("OTHER-BILLER", "AQUACO", 100m, PaymentStatuses.Completed);
        _clock.Advance(TimeSpan.FromDays(1));
        _payments.Add("TOMORROW", "ELECTROCO", 100m, PaymentStatuses.Completed);
        File("ELECTROCO", Entry("TODAY", 100m));

        var report = await Run();

        Assert.Equal(["TODAY"], report.Items.Select(i => i.PaymentReference).ToArray());
    }

    [Fact]
    public async Task ManyBillers_AreReportedInOneReport_SortedByCode()
    {
        _payments.Add("E1", "ELECTROCO", 10m, PaymentStatuses.Completed);
        _payments.Add("A1", "AQUACO", 20m, PaymentStatuses.Completed);
        File("ELECTROCO", Entry("E1", 10m));
        File("AQUACO", Entry("A1", 20m));

        var report = await Run();

        Assert.Equal(["AQUACO", "ELECTROCO"], report.Billers.Select(b => b.BillerCode).ToArray());
        Assert.Equal(2, report.Matched);
    }

    // ---------- the report ----------

    [Fact]
    public async Task TheReportIsSaved_AndARerunReplacesIt()
    {
        _payments.Add("P1", "ELECTROCO", 100m, PaymentStatuses.Completed);
        File("ELECTROCO", Entry("P1", 100m));

        var first = await Run();
        var second = await Run();

        var saved = await _payments.GetAsync(Day, CancellationToken.None);
        Assert.Equal(second.GeneratedAt, saved!.GeneratedAt);
        Assert.Single(saved.Items);
        Assert.NotEqual(first.Items[0].Id, saved.Items[0].Id);
        Assert.Null(await _payments.GetAsync(Day.AddDays(1), CancellationToken.None));
    }

    [Fact]
    public async Task MarkingAnItemReviewed_RemovesItFromWhatNeedsReview()
    {
        _payments.Add("P1", "ELECTROCO", 100m, PaymentStatuses.Failed);
        File("ELECTROCO", Entry("P1", 100m));
        var report = await Run();
        var item = ItemFor(report, "P1");

        Assert.True(await _payments.MarkReviewedAsync(item.Id, "support-1", _clock.Now, CancellationToken.None));

        var saved = await _payments.GetAsync(Day, CancellationToken.None);
        Assert.Equal(0, saved!.NeedsReview);
        Assert.Equal("support-1", saved.Items.Single().ReviewedBy);
        Assert.False(await _payments.MarkReviewedAsync(Guid.NewGuid(), "support-1", _clock.Now, CancellationToken.None));
    }
}

public class SettlementSourceTests
{
    private static readonly DateOnly Day = new(2026, 12, 13);

    private static HttpResponseMessage Csv(string csv, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(csv) };

    private static StubHandler Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) => new(respond);

    // ---------- AquaCo ----------

    [Fact]
    public async Task AquaCo_ReadsItsOwnColumns()
    {
        var handler = Handler(_ => Csv("transactionId,receiptNo,subscriberNo,amount,paidAt\nPL-1,AQ-R-1,7001001,180.75,2026-12-13T09:30:00Z\nPL-2,AQ-R-2,7001002,95.00,2026-12-13T10:00:00Z\n"));
        var source = new AquaCoSettlementSource(new StubHttpClientFactory(handler), TestRegistry.With(10, "AQUACO"));

        var file = await source.FetchAsync(Day, CancellationToken.None);

        Assert.Equal("AQUACO", file!.BillerCode);
        Assert.Equal(2, file.Entries.Count);
        Assert.Equal("PL-1", file.Entries[0].PayLinkReference);
        Assert.Equal("AQ-R-1", file.Entries[0].BillerReference);
        Assert.Equal(180.75m, file.Entries[0].Amount);
        Assert.Equal("http://aquaco.test/api/settlement?date=2026-12-13", handler.Requests.Single().Url);
    }

    [Fact]
    public async Task AquaCo_ARowWithTheWrongNumberOfColumns_FailsTheWholeFile()
    {
        var handler = Handler(_ => Csv("transactionId,receiptNo,subscriberNo,amount,paidAt\nPL-1,AQ-R-1,7001001\n"));
        var source = new AquaCoSettlementSource(new StubHttpClientFactory(handler), TestRegistry.With(10, "AQUACO"));

        await Assert.ThrowsAsync<FormatException>(() => source.FetchAsync(Day, CancellationToken.None));
    }

    [Fact]
    public async Task AquaCo_NotFound_MeansNoFile_AndAServerErrorThrows()
    {
        var missing = new AquaCoSettlementSource(new StubHttpClientFactory(Handler(_ => Csv("", HttpStatusCode.NotFound))), TestRegistry.With(10, "AQUACO"));
        var broken = new AquaCoSettlementSource(new StubHttpClientFactory(Handler(_ => Csv("", HttpStatusCode.InternalServerError))), TestRegistry.With(10, "AQUACO"));

        Assert.Null(await missing.FetchAsync(Day, CancellationToken.None));
        await Assert.ThrowsAsync<HttpRequestException>(() => broken.FetchAsync(Day, CancellationToken.None));
    }

    // ---------- TopUpNet ----------

    [Fact]
    public async Task TopUpNet_ReadsItsOwnColumns()
    {
        var handler = Handler(_ => Csv("reference,topUpNetReference,phoneNumber,amount,completedAt\nPL-9,TN-9,01012345678,50.00,2026-12-13T09:30:00Z\n"));
        var source = new TopUpNetSettlementSource(new StubHttpClientFactory(handler), TestRegistry.With(10, "TOPUPNET"));

        var file = await source.FetchAsync(Day, CancellationToken.None);

        var entry = Assert.Single(file!.Entries);
        Assert.Equal("PL-9", entry.PayLinkReference);
        Assert.Equal("TN-9", entry.BillerReference);
        Assert.Equal(50.00m, entry.Amount);
        Assert.Equal("http://topupnet.test/api/v1/settlement?date=2026-12-13", handler.Requests.Single().Url);
    }

    [Fact]
    public async Task TopUpNet_AnEmptyFile_IsAFileWithNoEntries()
    {
        var handler = Handler(_ => Csv("reference,topUpNetReference,phoneNumber,amount,completedAt\n"));
        var source = new TopUpNetSettlementSource(new StubHttpClientFactory(handler), TestRegistry.With(10, "TOPUPNET"));

        var file = await source.FetchAsync(Day, CancellationToken.None);

        Assert.Empty(file!.Entries);
    }
}
