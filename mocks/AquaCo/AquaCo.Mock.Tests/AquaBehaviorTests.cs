using AquaCo.Mock.Models;
using AquaCo.Mock.Services;
using Microsoft.AspNetCore.Mvc;

namespace AquaCo.Mock.Tests;

public class AquaBehaviorTests
{
    private static AquaBehavior Behavior(MockMode mode = MockMode.Normal, int delayMs = 0, bool recordOnTimeout = true) =>
        new(new AquaSettingsHolder(new AquaSettings(mode, delayMs, delayMs, "3001", recordOnTimeout)));

    private static CancellationToken Cancelled()
    {
        var cts = new CancellationTokenSource();
        cts.Cancel();
        return cts.Token;
    }

    private static readonly Func<AquaSettings, IActionResult> Fail = s => new ContentResult { Content = "fail:" + s.ErrorCode };
    private static readonly Func<IActionResult> Down = () => new ContentResult { Content = "down" };

    [Fact]
    public async Task Normal_RunsTheAction()
    {
        var calls = 0;

        await Behavior().ExecuteAsync(true, () => { calls++; return new OkResult(); }, Fail, Down, CancellationToken.None);

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Down_UsesTheDownResult_WithoutRunningTheAction()
    {
        var calls = 0;

        var result = await Behavior(MockMode.Down).ExecuteAsync(true, () => { calls++; return new OkResult(); }, Fail, Down, CancellationToken.None);

        Assert.Equal("down", Assert.IsType<ContentResult>(result).Content);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Fail_UsesTheFailResult_WithConfiguredCode_WithoutRunningTheAction()
    {
        var calls = 0;

        var result = await Behavior(MockMode.Fail).ExecuteAsync(true, () => { calls++; return new OkResult(); }, Fail, Down, CancellationToken.None);

        Assert.Equal("fail:3001", Assert.IsType<ContentResult>(result).Content);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Payment_CallerGivesUpDuringDelay_RecordOnTimeoutTrue_PaymentStillRecorded()
    {
        var calls = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Behavior(delayMs: 5_000, recordOnTimeout: true)
                .ExecuteAsync(true, () => { calls++; return new OkResult(); }, Fail, Down, Cancelled()));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Payment_CallerGivesUpDuringDelay_RecordOnTimeoutFalse_NothingRecorded()
    {
        var calls = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Behavior(delayMs: 5_000, recordOnTimeout: false)
                .ExecuteAsync(true, () => { calls++; return new OkResult(); }, Fail, Down, Cancelled()));

        Assert.Equal(0, calls);
    }

    [Fact]
    public void DefaultSettings_AreTwoToFourSeconds()
    {
        Assert.Equal(2000, AquaSettings.Defaults.MinDelayMs);
        Assert.Equal(4000, AquaSettings.Defaults.MaxDelayMs);
        Assert.InRange(AquaSettings.Defaults.PickDelayMs(), 2000, 4000);
    }
}
