using TopUpNet.Mock.Models;
using TopUpNet.Mock.Services;

namespace TopUpNet.Mock.Tests;

public class TopUpStoreTests
{
    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly DateTimeOffset Start = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);
    private static TopUpSettings Settings(CallbackOutcome outcome = CallbackOutcome.Success, int delayMs = 1000) =>
        TopUpSettings.Defaults with { CallbackOutcome = outcome, CallbackDelayMs = delayMs, FailureReason = "NO_CREDIT" };

    [Fact]
    public void Accept_FirstCall_Creates_AndStatusIsAcceptedUntilCompleteAt()
    {
        var clock = new MutableClock(Start);
        var store = new TopUpStore(clock);
        var result = store.Accept("R1", "01012345678", 50m, "http://x/cb", Settings());
        Assert.True(result.Created);
        Assert.StartsWith("TN-", result.Record.TopUpNetReference);
        Assert.Equal(TopUpStatuses.Accepted, result.Record.StatusAt(Start.AddMilliseconds(999)));
        Assert.Equal(TopUpStatuses.Success, result.Record.StatusAt(Start.AddMilliseconds(1000)));
    }

    [Fact]
    public void Accept_FailedOutcome_CarriesTheReason()
    {
        var store = new TopUpStore(new MutableClock(Start));
        var record = store.Accept("R1", "01012345678", 50m, "http://x/cb", Settings(CallbackOutcome.Failed)).Record;
        Assert.Equal(TopUpStatuses.Failed, record.FinalStatus);
        Assert.Equal("NO_CREDIT", record.FailureReason);
    }

    [Fact]
    public void Accept_SameReference_ReturnsFirstRecord_NotCreated()
    {
        var store = new TopUpStore(new MutableClock(Start));
        var first = store.Accept("R1", "01012345678", 50m, "http://x/cb", Settings());
        var second = store.Accept("R1", "01012345678", 50m, "http://x/cb", Settings());
        Assert.False(second.Created);
        Assert.Equal(first.Record.TopUpNetReference, second.Record.TopUpNetReference);
    }

    [Fact]
    public void GetSettledForDate_ListsOnlyCompletedSuccesses_OnTheirDay()
    {
        var clock = new MutableClock(Start);
        var store = new TopUpStore(clock);
        store.Accept("OK", "01012345678", 10m, "http://x/cb", Settings());
        store.Accept("BAD", "01012345678", 10m, "http://x/cb", Settings(CallbackOutcome.Failed));
        store.Accept("LATER", "01012345678", 10m, "http://x/cb", Settings(delayMs: 60_000));
        clock.Now = Start.AddSeconds(5);
        Assert.Equal(["OK"], store.GetSettledForDate(new DateOnly(2026, 12, 11)).Select(r => r.Reference));
        Assert.Empty(store.GetSettledForDate(new DateOnly(2026, 12, 12)));
    }

    [Fact]
    public void Clear_RemovesRecords()
    {
        var store = new TopUpStore(new MutableClock(Start));
        store.Accept("R1", "01012345678", 10m, "http://x/cb", Settings());
        store.Clear();
        Assert.Null(store.Find("R1"));
    }
}
