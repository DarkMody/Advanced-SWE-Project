using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Ports;
using PayLink.Api.BillerIntegration.Reconciliation;
using PayLink.Api.Modules.Notifications.Eventing;
using PayLink.Api.Modules.Audit;
using PayLink.Api.Persistence;

namespace PayLink.Tests.BillerIntegration;

/// <summary>Reconciliation over the broker (ADR-005): request -> worker -> saved report -> completed event.</summary>
public class ReconciliationBrokerTests
{
    private static readonly DateOnly Day = new(2026, 12, 13);
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero));
    private readonly InMemoryPaymentSystem _payments;
    private readonly InMemoryPayLinkStore _accounts = new();
    private readonly AuditService _audit;
    private readonly InMemoryEventBus _bus = new(NullLogger<InMemoryEventBus>.Instance);

    public ReconciliationBrokerTests()
    {
        _payments = new InMemoryPaymentSystem(_clock);
        _audit = new AuditService(_accounts);
    }

    private ReconciliationController Controller(
        Guid userId,
        ReconciliationOptions? options = null,
        IReconciliationRequestPublisher? publisher = null)
    {
        var httpContext = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection()
                .AddSingleton<IWebHostEnvironment>(new DevelopmentWebHostEnvironment())
                .BuildServiceProvider()
        };
        var controller = new ReconciliationController(Service(), _payments, _clock, _accounts, _audit, options, publisher)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
        controller.HttpContext.Request.Headers["X-User-Id"] = userId.ToString();
        // Deliberately send a forged role: the controller must use the persisted user's role instead.
        controller.HttpContext.Request.Headers["X-User-Role"] = "Admin";
        return controller;
    }

    private sealed class DevelopmentWebHostEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = Microsoft.Extensions.Hosting.Environments.Development;
        public string ApplicationName { get; set; } = "PayLink.Tests";
        public string WebRootPath { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class FakeSource(string code, Func<SettlementFile?> fetch) : ISettlementSource
    {
        public string BillerCode => code;

        public Task<SettlementFile?> FetchAsync(DateOnly date, CancellationToken ct) => Task.FromResult(fetch());
    }

    private ReconciliationService Service() => new(
        [new FakeSource("ELECTROCO", () => new SettlementFile("ELECTROCO", Day, "e.csv",
            [new SettlementEntry("P1", "B-1", 100m, new DateTimeOffset(2026, 12, 13, 9, 0, 0, TimeSpan.Zero))]))],
        _payments, _payments, _payments, _clock, NullLogger<ReconciliationService>.Instance);

    private ReconciliationWorker Worker()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => Service());
        return new ReconciliationWorker(_bus, services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            _clock, NullLogger<ReconciliationWorker>.Instance);
    }

    private async Task<string> NextMessageAsync(string stream, Func<Task> action)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var consuming = _bus.SubscribeAsync(stream, "test-group", "test", (payload, _) =>
        {
            received.TrySetResult(payload);
            return Task.CompletedTask;
        }, cts.Token);

        await action();
        var message = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cts.CancelAsync();
        await consuming;
        return message;
    }

    [Fact]
    public void TheEvents_SurviveASerializationRoundTrip()
    {
        var request = new ReconciliationRequestedEvent(Guid.NewGuid(), Day, "nightly", _clock.GetUtcNow());
        var done = new ReconciliationCompletedEvent(request.RequestId, Day, 3, 1, 2, _clock.GetUtcNow());

        Assert.Equal(request, ReconciliationRequestedEvent.Deserialize(request.Serialize()));
        Assert.Equal(done, ReconciliationCompletedEvent.Deserialize(done.Serialize()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"date\": 5}")]
    public void AnUnreadablePayload_IsNull_NotAnException(string payload)
    {
        Assert.Null(ReconciliationRequestedEvent.Deserialize(payload));
    }

    [Fact]
    public async Task Publisher_PutsARequestOnTheRequestStream()
    {
        var publisher = new BrokerReconciliationRequestPublisher(_bus, _clock);
        ReconciliationRequestedEvent? sent = null;

        var payload = await NextMessageAsync(ReconciliationStreams.Requests,
            async () => sent = await publisher.RequestAsync(Day, "support", CancellationToken.None));

        var received = ReconciliationRequestedEvent.Deserialize(payload);
        Assert.NotNull(received);
        Assert.Equal(sent!.RequestId, received!.RequestId);
        Assert.Equal(Day, received.Date);
        Assert.Equal("support", received.RequestedBy);
    }

    [Fact]
    public async Task Worker_RunsTheRequestedDay_SavesTheReport_AndAnnouncesIt()
    {
        _payments.Add("P1", "ELECTROCO", 100m, PaymentStatuses.Unknown);
        var request = new ReconciliationRequestedEvent(Guid.NewGuid(), Day, "nightly", _clock.GetUtcNow());

        var payload = await NextMessageAsync(ReconciliationStreams.Completed,
            () => Worker().HandleAsync(request.Serialize(), CancellationToken.None));

        var report = await _payments.GetAsync(Day, CancellationToken.None);
        Assert.NotNull(report);
        Assert.Equal(1, report!.AutoResolved); // the Unknown payment found in the file was completed

        var done = ReconciliationCompletedEvent.Deserialize(payload);
        Assert.NotNull(done);
        Assert.Equal(request.RequestId, done!.RequestId);
        Assert.Equal(Day, done.Date);
        Assert.Equal(report.AutoResolved, done.AutoResolved);
    }

    [Fact]
    public async Task Worker_RunningTheSameRequestTwice_LeavesOneReport_AndChangesThePaymentOnce()
    {
        // The broker delivers at least once, so a duplicate request must be harmless.
        _payments.Add("P1", "ELECTROCO", 100m, PaymentStatuses.Unknown);
        var payload = new ReconciliationRequestedEvent(Guid.NewGuid(), Day, "nightly", _clock.GetUtcNow()).Serialize();
        var worker = Worker();

        await worker.HandleAsync(payload, CancellationToken.None);
        await worker.HandleAsync(payload, CancellationToken.None);

        Assert.Equal(PaymentStatuses.Completed, _payments.Get("P1").Status);
        Assert.NotNull(await _payments.GetAsync(Day, CancellationToken.None));
    }

    [Fact]
    public async Task Worker_IgnoresAnUnreadableRequest()
    {
        await Worker().HandleAsync("garbage", CancellationToken.None);

        Assert.Null(await _payments.GetAsync(Day, CancellationToken.None));
    }

    [Fact]
    public async Task Controller_InPublisherMode_AnswersAcceptedAndRunsNothingItself()
    {
        var controller = Controller(
            Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1"),
            new ReconciliationOptions { Mode = ReconciliationMode.Publisher },
            new BrokerReconciliationRequestPublisher(_bus, _clock));

        var result = await controller.Run(Day, CancellationToken.None);

        Assert.IsType<AcceptedResult>(result);
        Assert.Null(await _payments.GetAsync(Day, CancellationToken.None)); // the worker has not run yet
    }

    [Fact]
    public async Task Controller_InEmbeddedMode_StillRunsNowAndReturnsTheReport()
    {
        _payments.Add("P1", "ELECTROCO", 100m, PaymentStatuses.Completed);
        var controller = Controller(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1"));

        var result = await controller.Run(Day, CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        Assert.NotNull(await _payments.GetAsync(Day, CancellationToken.None));
    }

    [Fact]
    public async Task Controller_RejectsCustomerEvenWhenTheRoleHeaderClaimsAdmin_AndAuditsTheAttempt()
    {
        var controller = Controller(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa4"));

        var result = await controller.Get(Day, CancellationToken.None);

        Assert.Equal(403, Assert.IsType<ObjectResult>(result).StatusCode);
        var denied = Assert.Single(_accounts.GetAllAuditRecordsSnapshot(), a => a.Action == "AccessDenied");
        Assert.Equal(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa4"), denied.ActorUserId);
        Assert.Equal("Customer", denied.ActorType);
    }

    [Fact]
    public async Task Controller_Review_UsesTheStoredSupportIdentityAndWritesAudit()
    {
        var itemId = Guid.NewGuid();
        var item = new ReconciliationItem(itemId, "ELECTROCO", "P-1", "B-1", 100m, 100m,
            "Failed", ReconciliationResults.StatusMismatch, ReconciliationResolutions.None);
        await _payments.SaveAsync(new ReconciliationReport(Day, _clock.GetUtcNow(), [], [item]), CancellationToken.None);
        var controller = Controller(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa2"));

        var result = await controller.Review(itemId, new ReconciliationController.ReviewRequest("Reviewed for test"), CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        var report = await _payments.GetAsync(Day, CancellationToken.None);
        var reviewed = Assert.Single(report!.Items);
        Assert.Equal("Support Agent", reviewed.ReviewedBy); // not a caller-supplied identity
        Assert.True(reviewed.IsReviewed);
        var audit = Assert.Single(_accounts.GetAllAuditRecordsSnapshot(), a => a.Action == "ReconciliationItemReviewed");
        Assert.Equal(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa2"), audit.ActorUserId);
        Assert.Equal("Support", audit.ActorType);
    }

    [Fact]
    public async Task Controller_NonAdminCannotRunReconciliation()
    {
        var controller = Controller(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa2"));

        var result = await controller.Run(Day, CancellationToken.None);

        Assert.Equal(403, Assert.IsType<ObjectResult>(result).StatusCode);
        Assert.Null(await _payments.GetAsync(Day, CancellationToken.None));
    }

    private sealed class DownPublisher : IReconciliationRequestPublisher
    {
        public Task<ReconciliationRequestedEvent> RequestAsync(DateOnly date, string requestedBy, CancellationToken ct) =>
            throw new InvalidOperationException("Redis is down");
    }

    [Fact]
    public async Task Controller_WhenTheBrokerIsDown_Answers503()
    {
        var controller = Controller(
            Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1"),
            new ReconciliationOptions { Mode = ReconciliationMode.Publisher }, new DownPublisher());

        var result = await controller.Run(Day, CancellationToken.None);

        Assert.Equal(503, Assert.IsType<ObjectResult>(result).StatusCode);
    }
}
