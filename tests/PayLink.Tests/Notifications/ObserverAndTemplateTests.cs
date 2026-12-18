using Microsoft.Extensions.Logging.Abstractions;
using PayLink.Api.Modules.Notifications;
using PayLink.Api.Modules.Notifications.Eventing;
using PayLink.Api.Payments;

namespace PayLink.Tests.Notifications;

public sealed class ObserverAndTemplateTests
{
    private sealed class ThrowingObserver : IPaymentEventObserver
    {
        public string Name => "throwing";

        public Task OnPaymentEventAsync(PaymentStateChangedEvent paymentEvent, CancellationToken ct) =>
            throw new InvalidOperationException("boom");
    }

    private sealed class CountingObserver : IPaymentEventObserver
    {
        public int Calls;
        public string Name => "counting";

        public Task OnPaymentEventAsync(PaymentStateChangedEvent paymentEvent, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Completed_SendsOneSmsAndOnePush_WithTheBillAmountFeeTotalAndReference()
    {
        var h = new NotificationHarness();
        var e = NotificationHarness.Event(PaymentState.Completed);

        await h.Subject.NotifyAsync(e, default);

        var sms = Assert.Single(h.Sms.Sent);
        var push = Assert.Single(h.Push.Sent);
        var email = Assert.Single(h.Email.Sent);
        foreach (var text in new[] { sms.Body, push.Body, email.Body })
        {
            Assert.Contains("350.00", text);
            Assert.Contains("2.50", text);
            Assert.Contains("352.50", text);
            Assert.Contains("PL-TEST0001", text);
        }
    }

    [Fact]
    public async Task Failed_TellsTheCustomerWhy_AndThatTheMoneyIsBack()
    {
        var h = new NotificationHarness();

        await h.Subject.NotifyAsync(NotificationHarness.Event(PaymentState.Refunded, reason: "Biller refused the payment (2001)"), default);

        var sms = Assert.Single(h.Sms.Sent).Body;
        Assert.Contains("Biller refused the payment (2001)", sms);
        Assert.Contains("back in your wallet", sms);
    }

    [Fact]
    public async Task Rejected_SaysNoMoneyWasTaken()
    {
        var h = new NotificationHarness();

        await h.Subject.NotifyAsync(NotificationHarness.Event(PaymentState.Rejected, reason: "Daily limit exceeded."), default);

        Assert.Contains("No money was taken", Assert.Single(h.Sms.Sent).Body);
    }

    [Fact]
    public async Task Unknown_SendsOnlyAPush_SoTheCustomerDoesNotPayTwice()
    {
        var h = new NotificationHarness();

        await h.Subject.NotifyAsync(NotificationHarness.Event(PaymentState.Unknown), default);

        Assert.Empty(h.Sms.Sent);
        Assert.Contains("do not pay again", Assert.Single(h.Push.Sent).Body);
    }

    [Theory]
    [InlineData(PaymentState.Initiated)]
    [InlineData(PaymentState.FundsHeld)]
    [InlineData(PaymentState.SentToBiller)]
    public async Task StatesThatAreNotResults_SendNothing(PaymentState state)
    {
        var h = new NotificationHarness();

        await h.Subject.NotifyAsync(NotificationHarness.Event(state), default);

        Assert.Empty(h.Sms.Sent);
        Assert.Empty(h.Push.Sent);
        Assert.Empty(h.Email.Sent);
    }

    [Fact]
    public async Task SameEventTwice_SendsOnce()
    {
        // At-least-once broker delivery and duplicate biller callbacks must not produce a second message (US-51).
        var h = new NotificationHarness();
        var paymentId = Guid.NewGuid();

        await h.Subject.NotifyAsync(NotificationHarness.Event(PaymentState.Completed, paymentId), default);
        await h.Subject.NotifyAsync(NotificationHarness.Event(PaymentState.Completed, paymentId), default);

        Assert.Single(h.Sms.Sent);
        Assert.Single(h.Push.Sent);
        Assert.Single(h.Email.Sent);
        Assert.Equal(3, (await h.ForPaymentAsync(paymentId)).Count);
    }

    [Fact]
    public async Task CustomerWithoutEmail_GetsSmsAndPushOnly()
    {
        var h = new NotificationHarness();
        var registered = await new PayLink.Api.Modules.AccountsAndWallet.AccountsAndWalletService(h.Accounts,
            new PayLink.Api.Modules.Audit.AuditService(h.Accounts)).RegisterCustomerAsync(
            new PayLink.Api.Modules.AccountsAndWallet.RegisterCustomerRequest("No Email", "01512345678", "Secret123"));
        Assert.True(registered.IsSuccess);
        var paymentId = Guid.NewGuid();

        await h.Subject.NotifyAsync(NotificationHarness.Event(PaymentState.Completed, paymentId, customerAccountId: registered.Value!.AccountId), default);

        var rows = await h.ForPaymentAsync(paymentId);
        Assert.Equal(2, rows.Count);
        Assert.DoesNotContain(rows, notification => notification.Channel == NotificationChannels.Email);
        Assert.Empty(h.Email.Sent);
    }

    [Fact]
    public async Task OneFailingObserver_DoesNotStopTheOthers_AndTheBrokerIsToldToRedeliver()
    {
        var counting = new CountingObserver();
        var subject = new PaymentEventSubject([new ThrowingObserver(), counting], NullLogger<PaymentEventSubject>.Instance);

        var failure = await Assert.ThrowsAsync<AggregateException>(() =>
            subject.NotifyAsync(NotificationHarness.Event(PaymentState.Completed), default));

        Assert.Single(failure.InnerExceptions);
        Assert.Equal(1, counting.Calls);
    }

    [Fact]
    public async Task Observers_CanBeAttachedAndDetachedAtRuntime()
    {
        var subject = new PaymentEventSubject([], NullLogger<PaymentEventSubject>.Instance);
        var counting = new CountingObserver();

        subject.Attach(counting);
        subject.Attach(counting); // attaching twice does not notify twice
        await subject.NotifyAsync(NotificationHarness.Event(PaymentState.Completed), default);
        subject.Detach(counting);
        await subject.NotifyAsync(NotificationHarness.Event(PaymentState.Completed), default);

        Assert.Equal(1, counting.Calls);
    }

    [Fact]
    public void Messages_DoNotContainThePhoneNumber()
    {
        var text = new MessageTemplates().Render(NotificationChannels.Sms, NotificationHarness.Event(PaymentState.Completed))!;

        Assert.DoesNotContain("01000000004", text);
    }

    [Fact]
    public void TheEvent_OnTheBroker_CarriesNoPersonalData()
    {
        var json = NotificationHarness.Event(PaymentState.Completed).Serialize();

        Assert.DoesNotContain("phone", json, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(PaymentState.Completed, PaymentStateChangedEvent.Deserialize(json)!.State);
    }
}
