using Microsoft.AspNetCore.Mvc;
using TopUpNet.Mock.Dtos;
using TopUpNet.Mock.Models;
using TopUpNet.Mock.Services;

namespace TopUpNet.Mock.Tests;

public class TopUpBehaviorTests
{
    private static TopUpBehavior Behavior(MockMode mode) =>
        new(new TopUpSettingsHolder(TopUpSettings.Defaults with { Mode = mode, AcceptDelayMs = 0 }));

    [Fact]
    public async Task Normal_RunsTheAction()
    {
        var calls = 0;
        await Behavior(MockMode.Normal).ExecuteAsync(true, () => { calls++; return new OkResult(); }, CancellationToken.None);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Down_Returns503_WithoutRunningTheAction()
    {
        var calls = 0;
        var result = await Behavior(MockMode.Down).ExecuteAsync(true, () => { calls++; return new OkResult(); }, CancellationToken.None);
        Assert.Equal(503, Assert.IsType<ObjectResult>(result).StatusCode);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Fail_Accept_ReturnsRejectedReply_WithConfiguredCode()
    {
        var calls = 0;
        var result = await Behavior(MockMode.Fail).ExecuteAsync(true, () => { calls++; return new OkResult(); }, CancellationToken.None);
        var body = Assert.IsType<TopUpResponse>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Equal("REJECTED", body.Status);
        Assert.Equal("OPERATOR_UNAVAILABLE", body.ErrorCode);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Fail_StatusQuery_Returns422()
    {
        var result = await Behavior(MockMode.Fail).ExecuteAsync(false, () => new OkResult(), CancellationToken.None);
        Assert.Equal(422, Assert.IsType<ObjectResult>(result).StatusCode);
    }
}
