using Microsoft.Extensions.Logging.Abstractions;
using PayLink.Api.Modules.Notifications;
using PayLink.Api.Modules.Notifications.Channels;
using PayLink.Api.Modules.Notifications.Eventing;
using PayLink.Api.Payments;
using PayLink.Api.Persistence;
using PayLink.Tests.BillerIntegration;

namespace PayLink.Tests.Notifications;

/// <summary>The whole notification side wired by hand: stores, mock providers, observers, broker and a clock the test moves.</summary>
internal sealed class NotificationHarness
{
    public InMemoryPayLinkStore Accounts { get; } = new();
    public InMemoryNotificationStore Notifications { get; } = new();
    public ManualClock Clock { get; } = new(new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero));
    public ProviderSwitch SmsOutage { get; } = new(false);
    public MockSmsProvider Sms { get; }
    public MockPushProvider Push { get; }
    public MockEmailProvider Email { get; }
    public NotificationDelivery Delivery { get; }
    public PaymentEventSubject Subject { get; }
    public InMemoryEventBus Bus { get; }
    public BrokerPaymentEventPublisher Publisher { get; }

    public NotificationHarness()
    {
        Sms = new MockSmsProvider(SmsOutage, Clock, NullLogger<MockSmsProvider>.Instance);
        Push = new MockPushProvider(Clock, NullLogger<MockPushProvider>.Instance);
        Email = new MockEmailProvider(Clock, NullLogger<MockEmailProvider>.Instance);
        INotificationChannel[] channels = [new SmsChannel(Sms), new PushChannel(Push), new EmailChannel(Email)];

        var settings = new NotificationSettings(Accounts);
        Delivery = new NotificationDelivery(channels, Notifications, Accounts, settings, Clock, NullLogger<NotificationDelivery>.Instance);

        var templates = new MessageTemplates();
        var observers = channels
            .Select(c => (IPaymentEventObserver)new ChannelNotificationObserver(
                c.Name, templates, Notifications, Accounts, Delivery, settings, Clock, NullLogger<ChannelNotificationObserver>.Instance))
            .ToArray();
        Subject = new PaymentEventSubject(observers, NullLogger<PaymentEventSubject>.Instance);

        Bus = new InMemoryEventBus(NullLogger<InMemoryEventBus>.Instance);
        Publisher = new BrokerPaymentEventPublisher(Bus, Clock, NullLogger<BrokerPaymentEventPublisher>.Instance);
    }

    public static PaymentStateChangedEvent Event(PaymentState state, Guid? paymentId = null, string? reason = null, Guid? customerAccountId = null) => new(
        Guid.NewGuid(), paymentId ?? Guid.NewGuid(), "PL-TEST0001", customerAccountId ?? PayLinkTestContext.DemoCustomerAccountId, "ELECTROCO",
        state, 350m, 2.50m, 352.50m, reason, DateTime.UtcNow);

    public async Task<IReadOnlyList<NotificationRecord>> ForPaymentAsync(Guid paymentId) =>
        await Notifications.GetForPaymentAsync(paymentId, default);

    /// <summary>Consume the in-memory broker in the background, like the worker does.</summary>
    public Task StartConsumer(CancellationToken ct) => Bus.SubscribeAsync(
        EventStreams.PaymentEvents, EventStreams.NotificationGroup, "test",
        async (payload, token) => await Subject.NotifyAsync(PaymentStateChangedEvent.Deserialize(payload)!, token), ct);
}
