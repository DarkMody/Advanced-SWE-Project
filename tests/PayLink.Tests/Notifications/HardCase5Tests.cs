using Microsoft.Extensions.Logging.Abstractions;
using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Requery;
using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Modules.Notifications;
using PayLink.Api.Payments;
using PayLink.Api.Shared;

namespace PayLink.Tests.Notifications;

/// <summary>
/// Hard case #5: the SMS provider is down when a payment completes.
/// The payment still completes; the SMS is retried and finally marked undelivered.
/// </summary>
public sealed class HardCase5Tests
{
    private static readonly Guid Customer = PayLinkTestContext.DemoCustomerAccountId;
    private static readonly Guid Electricity = Guid.Parse("33333333-3333-3333-3333-333333333301");

    private sealed class ConfirmingGateway : IBillerGateway
    {
        public Task<BillInquiryResult> InquireAsync(BillInquiryRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<BillerPaymentResult> PayAsync(BillerPaymentRequest request, CancellationToken ct = default) =>
            Task.FromResult(BillerPaymentResult.Confirmed("B-1"));

        public Task<BillerPaymentResult> QueryStatusAsync(string billerCode, string reference, CancellationToken ct = default) =>
            Task.FromResult(BillerPaymentResult.Confirmed("B-1"));
    }

    private static async Task<T> EventuallyAsync<T>(Func<Task<T>> read, Func<T, bool> done)
    {
        for (var i = 0; i < 100; i++)
        {
            var value = await read();
            if (done(value))
                return value;
            await Task.Delay(50);
        }

        return await read();
    }

    [Fact]
    public async Task SmsProviderDown_PaymentStillCompletes_SmsRetriedThenUndelivered_PushDelivered()
    {
        var h = new NotificationHarness();
        h.SmsOutage.IsDown = true;
        using var stop = new CancellationTokenSource();
        var consumer = h.StartConsumer(stop.Token);

        await h.Accounts.CreditTopUpAtomicAsync(Customer, LedgerEntryType.TopUpCard, 1000m, null, "TopUp", "test", null,
            RequestActor.System, DateTime.UtcNow);
        var payments = new PaymentProcessingService(h.Accounts, new ConfirmingGateway(), h.Accounts, RetryPolicy.Default,
            TimeProvider.System, PayLinkFraudChecks.CreateDefaultChain(), NullLogger<PaymentProcessingService>.Instance, h.Publisher);

        // 1. The payment completes although SMS is down.
        var payment = await payments.ProcessAsync(new PaymentCommand(Customer, null, Electricity, "ELECTROCO", "hc5",
            "hash", """{"meter_number":"123456"}""", 350m, 2.50m, 0));
        Assert.Equal(PaymentState.Completed, payment.State);
        var balance = (await h.Accounts.GetWalletBalanceAsync(Customer))!;
        Assert.Equal(647.50m, balance.AvailableBalance);
        Assert.Equal(0m, balance.HeldBalance);

        // 2. The notification side (a different "service") picks the event up from the broker.
        var rows = await EventuallyAsync(() => h.ForPaymentAsync(payment.Id),
            r => r.Count == 3 &&
                 r.Any(n => n.Channel == NotificationChannels.Push && n.Status == NotificationStatuses.Sent) &&
                 r.Any(n => n.Channel == NotificationChannels.Email && n.Status == NotificationStatuses.Sent) &&
                 r.Any(n => n.Channel == NotificationChannels.Sms && n.Status == NotificationStatuses.Pending));
        Assert.Equal(NotificationStatuses.Sent, rows.Single(n => n.Channel == NotificationChannels.Push).Status);
        Assert.Equal(NotificationStatuses.Sent, rows.Single(n => n.Channel == NotificationChannels.Email).Status);
        Assert.Equal(NotificationStatuses.Pending, rows.Single(n => n.Channel == NotificationChannels.Sms).Status);

        // 3. The SMS is retried 3 times (after 30 s, 2 min, 10 min) and then marked undelivered.
        foreach (var wait in new[] { 30, 120, 600 })
        {
            h.Clock.Advance(TimeSpan.FromSeconds(wait));
            await h.Delivery.RunDueRetriesAsync(10, default);
        }

        var sms = (await h.ForPaymentAsync(payment.Id)).Single(n => n.Channel == NotificationChannels.Sms);
        Assert.Equal(NotificationStatuses.Undelivered, sms.Status);
        Assert.Equal(4, sms.AttemptCount);

        // 4. Through all of this the payment stayed Completed and the money was charged once.
        Assert.Equal(PaymentState.Completed, (await h.Accounts.GetAsync(payment.Id, default)).State);
        Assert.Equal(647.50m, (await h.Accounts.GetWalletBalanceAsync(Customer))!.AvailableBalance);

        stop.Cancel();
        await consumer;
    }

    [Fact]
    public async Task BrokerDown_PaymentStillCompletes()
    {
        var h = new NotificationHarness();
        var brokenPublisher = new BrokenPublisher();
        await h.Accounts.CreditTopUpAtomicAsync(Customer, LedgerEntryType.TopUpCard, 1000m, null, "TopUp", "test", null,
            RequestActor.System, DateTime.UtcNow);
        var payments = new PaymentProcessingService(h.Accounts, new ConfirmingGateway(), h.Accounts, RetryPolicy.Default,
            TimeProvider.System, PayLinkFraudChecks.CreateDefaultChain(), NullLogger<PaymentProcessingService>.Instance, brokenPublisher);

        var payment = await payments.ProcessAsync(new PaymentCommand(Customer, null, Electricity, "ELECTROCO", "hc5b",
            "hash", """{"meter_number":"123456"}""", 350m, 2.50m, 0));

        Assert.Equal(PaymentState.Completed, payment.State);
        Assert.Equal(1, brokenPublisher.Calls);
    }

    private sealed class BrokenPublisher : PayLink.Api.Modules.Notifications.Eventing.IPaymentEventPublisher
    {
        public int Calls;

        public Task PublishAsync(PaymentSnapshot payment, string? reason, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            throw new InvalidOperationException("Redis is down.");
        }
    }
}
