using PayLink.Api.Modules.Audit;
using PayLink.Api.Modules.Notifications;
using PayLink.Api.Payments;

namespace PayLink.Tests.Notifications;

/// <summary>FR-23 / US-52: retry 3 times after the first attempt, then Undelivered; permanent errors are not retried.</summary>
public sealed class NotificationRetryTests
{
    private static readonly RetrySettings Rules = new(3, [30, 120, 600]);
    private static readonly DateTime Now = new(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);

    private static NotificationRecord Pending() => new()
    {
        Id = Guid.NewGuid(),
        UserId = Guid.NewGuid(),
        Channel = NotificationChannels.Sms,
        EventType = NotificationEventTypes.PaymentCompleted,
        RenderedBody = "x",
        Status = NotificationStatuses.Pending,
        CreatedAtUtc = Now
    };

    [Fact]
    public void Success_MarksSent()
    {
        var result = NotificationDelivery.Decide(Pending(), DeliveryResult.Ok, 1, Rules, Now);

        Assert.Equal(NotificationStatuses.Sent, result.Status);
        Assert.Null(result.NextRetryAtUtc);
    }

    [Theory]
    [InlineData(1, 30)]
    [InlineData(2, 120)]
    [InlineData(3, 600)]
    public void TemporaryFailure_IsRetriedAfterTheConfiguredDelay(int attempt, int delaySeconds)
    {
        var result = NotificationDelivery.Decide(Pending(), DeliveryResult.Temporary("down"), attempt, Rules, Now);

        Assert.Equal(NotificationStatuses.Pending, result.Status);
        Assert.Equal(Now.AddSeconds(delaySeconds), result.NextRetryAtUtc);
    }

    [Fact]
    public void FourthFailure_IsUndelivered_FirstAttemptPlusThreeRetries()
    {
        var result = NotificationDelivery.Decide(Pending(), DeliveryResult.Temporary("down"), 4, Rules, Now);

        Assert.Equal(NotificationStatuses.Undelivered, result.Status);
        Assert.Equal(4, result.AttemptCount);
        Assert.Null(result.NextRetryAtUtc);
    }

    [Fact]
    public void PermanentError_IsUndeliveredAtOnce()
    {
        var result = NotificationDelivery.Decide(Pending(), DeliveryResult.Permanent("invalid number"), 1, Rules, Now);

        Assert.Equal(NotificationStatuses.Undelivered, result.Status);
        Assert.Equal(1, result.AttemptCount);
    }

    [Fact]
    public async Task FullCycle_SmsProviderDown_FourAttemptsThenUndelivered_PushStillSent()
    {
        var h = new NotificationHarness();
        h.SmsOutage.IsDown = true;
        var e = NotificationHarness.Event(PaymentState.Completed);

        await h.Subject.NotifyAsync(e, default);                       // attempt 1
        var sms = (await h.ForPaymentAsync(e.PaymentId)).Single(n => n.Channel == NotificationChannels.Sms);
        Assert.Equal(NotificationStatuses.Pending, sms.Status);

        foreach (var wait in new[] { 30, 120, 600 })                    // retries 1, 2, 3
        {
            h.Clock.Advance(TimeSpan.FromSeconds(wait));
            Assert.Equal(1, await h.Delivery.RunDueRetriesAsync(10, default));
        }

        var all = await h.ForPaymentAsync(e.PaymentId);
        var finalSms = all.Single(n => n.Channel == NotificationChannels.Sms);
        var push = all.Single(n => n.Channel == NotificationChannels.Push);
        Assert.Equal(NotificationStatuses.Undelivered, finalSms.Status);
        Assert.Equal(4, finalSms.AttemptCount);
        Assert.Equal(4, (await h.Notifications.GetAttemptsAsync(finalSms.Id, default)).Count);
        Assert.Equal(NotificationStatuses.Sent, push.Status);

        h.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await h.Delivery.RunDueRetriesAsync(10, default)); // no more attempts, no fallback channel
    }

    [Fact]
    public async Task ProviderRecovers_TheRetrySucceeds_AndNothingIsSentTwice()
    {
        var h = new NotificationHarness();
        h.SmsOutage.IsDown = true;
        var e = NotificationHarness.Event(PaymentState.Completed);
        await h.Subject.NotifyAsync(e, default);

        h.SmsOutage.IsDown = false;
        h.Clock.Advance(TimeSpan.FromSeconds(30));
        await h.Delivery.RunDueRetriesAsync(10, default);
        h.Clock.Advance(TimeSpan.FromHours(1));
        await h.Delivery.RunDueRetriesAsync(10, default);

        var sms = (await h.ForPaymentAsync(e.PaymentId)).Single(n => n.Channel == NotificationChannels.Sms);
        Assert.Equal(NotificationStatuses.Sent, sms.Status);
        Assert.Equal(2, sms.AttemptCount);
        Assert.Single(h.Sms.Sent);
    }

    [Fact]
    public async Task RetryRules_AreConfiguration()
    {
        var h = new NotificationHarness();
        var current = (await h.Accounts.GetSystemConfigAsync(NotificationSettings.MaxRetriesKey))!;
        var audit = new AuditRecord { Id = Guid.NewGuid(), ActorType = "Admin", Action = "ConfigUpdated", EntityType = "SystemConfiguration", EntityId = current.ConfigKey, Reason = "test", OccurredAtUtc = DateTime.UtcNow };
        Assert.True((await h.Accounts.UpdateSystemConfigAsync(NotificationSettings.MaxRetriesKey, "1", current.Version, audit, DateTime.UtcNow)).IsSuccess);

        h.SmsOutage.IsDown = true;
        var e = NotificationHarness.Event(PaymentState.Completed);
        await h.Subject.NotifyAsync(e, default);
        h.Clock.Advance(TimeSpan.FromSeconds(30));
        await h.Delivery.RunDueRetriesAsync(10, default);

        var sms = (await h.ForPaymentAsync(e.PaymentId)).Single(n => n.Channel == NotificationChannels.Sms);
        Assert.Equal(NotificationStatuses.Undelivered, sms.Status);
        Assert.Equal(2, sms.AttemptCount); // one retry allowed
    }
}
