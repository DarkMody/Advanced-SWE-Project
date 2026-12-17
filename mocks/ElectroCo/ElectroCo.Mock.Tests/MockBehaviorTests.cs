using ElectroCo.Mock.Dtos;
using ElectroCo.Mock.Models;
using ElectroCo.Mock.Services;
using Microsoft.AspNetCore.Mvc;
namespace ElectroCo.Mock.Tests;
public class MockBehaviorTests
{
    private static MockBehavior Behavior(MockMode mode = MockMode.Normal, int delayMs = 0, bool recordOnTimeout = true) => new(new MockSettingsHolder(new MockSettings(mode, delayMs, "BILLER_REJECTED", recordOnTimeout)));
    private static CancellationToken Cancelled() { var cts = new CancellationTokenSource(); cts.Cancel(); return cts.Token; }
    [Fact] public async Task Normal_RunsTheAction() { var calls = 0; await Behavior().ExecuteAsync(true, () => { calls++; return new OkResult(); }, CancellationToken.None); Assert.Equal(1, calls); }
    [Fact] public async Task Down_Returns503_WithoutRunningTheAction() { var calls = 0; var result = await Behavior(MockMode.Down).ExecuteAsync(true, () => { calls++; return new OkResult(); }, CancellationToken.None); var obj = Assert.IsType<ObjectResult>(result); Assert.Equal(503, obj.StatusCode); Assert.IsType<ErrorResponse>(obj.Value); Assert.Equal(0, calls); }
    [Fact] public async Task Fail_Payment_ReturnsRefused_WithConfiguredCode_WithoutRunningTheAction() { var calls = 0; var result = await Behavior(MockMode.Fail).ExecuteAsync(true, () => { calls++; return new OkResult(); }, CancellationToken.None); var body = Assert.IsType<PaymentResponse>(Assert.IsType<OkObjectResult>(result).Value); Assert.Equal("REFUSED", body.Status); Assert.Equal("BILLER_REJECTED", body.ErrorCode); Assert.Equal(0, calls); }
    [Fact] public async Task Fail_NonPayment_Returns422() { var result = await Behavior(MockMode.Fail).ExecuteAsync(false, () => new OkResult(), CancellationToken.None); Assert.Equal(422, Assert.IsType<ObjectResult>(result).StatusCode); }
    [Fact] public async Task Payment_CallerGivesUpDuringDelay_RecordOnTimeoutTrue_PaymentStillRecorded() { var calls = 0; await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Behavior(delayMs: 5000, recordOnTimeout: true).ExecuteAsync(true, () => { calls++; return new OkResult(); }, Cancelled())); Assert.Equal(1, calls); }
    [Fact] public async Task Payment_CallerGivesUpDuringDelay_RecordOnTimeoutFalse_NothingRecorded() { var calls = 0; await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Behavior(delayMs: 5000, recordOnTimeout: false).ExecuteAsync(true, () => { calls++; return new OkResult(); }, Cancelled())); Assert.Equal(0, calls); }
}
