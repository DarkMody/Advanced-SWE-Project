using Microsoft.Extensions.DependencyInjection.Extensions;
using PayLink.Api.Modules.Notifications.Channels;
using PayLink.Api.Modules.Notifications.Eventing;

namespace PayLink.Api.Modules.Notifications;

public static class NotificationsModule
{
    /// <summary>
    /// Registers the Notifications module. Configuration:
    /// <c>Notifications:Mode</c> = Embedded (default) | Publisher | Consumer, <c>Redis:ConnectionString</c> (broker),
    /// <c>Notifications:Sms:SimulateOutage</c> (start with the SMS provider down).
    /// Without Redis the module uses an in-process broker and only supports Embedded mode.
    /// </summary>
    public static IServiceCollection AddNotifications(
        this IServiceCollection services, IConfiguration configuration, string? postgresConnectionString)
    {
        var mode = Enum.Parse<NotificationMode>(configuration["Notifications:Mode"] ?? nameof(NotificationMode.Embedded), ignoreCase: true);
        var redis = configuration["Redis:ConnectionString"];

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(new NotificationOptions(mode,
            configuration.GetValue("Notifications:SweepIntervalSeconds", 5)));

        // The broker.
        if (!string.IsNullOrWhiteSpace(redis))
        {
            services.AddSingleton<IEventBus>(sp => new RedisEventBus(redis, sp.GetRequiredService<ILogger<RedisEventBus>>()));
        }
        else if (mode == NotificationMode.Embedded)
        {
            services.AddSingleton<IEventBus, InMemoryEventBus>();
        }
        else
        {
            throw new InvalidOperationException($"Notifications:Mode '{mode}' needs Redis:ConnectionString (an in-process broker cannot connect two containers).");
        }

        services.AddSingleton<IPaymentEventPublisher, BrokerPaymentEventPublisher>();

        // Storage.
        services.AddSingleton<INotificationStore>(_ => string.IsNullOrWhiteSpace(postgresConnectionString)
            ? new InMemoryNotificationStore()
            : new PostgresNotificationStore(postgresConnectionString));

        // Providers (mocks) and the channels that use them.
        services.AddSingleton(new ProviderSwitch(configuration.GetValue("Notifications:Sms:SimulateOutage", false)));
        services.AddSingleton<MockSmsProvider>();
        services.AddSingleton<ISmsProvider>(sp => sp.GetRequiredService<MockSmsProvider>());
        services.AddSingleton<MockPushProvider>();
        services.AddSingleton<IPushProvider>(sp => sp.GetRequiredService<MockPushProvider>());
        services.AddSingleton<MockEmailProvider>();
        services.AddSingleton<IEmailProvider>(sp => sp.GetRequiredService<MockEmailProvider>());
        services.AddNotificationChannel<SmsChannel>();
        services.AddNotificationChannel<PushChannel>();
        services.AddNotificationChannel<EmailChannel>();

        services.AddSingleton<IMessageTemplates, MessageTemplates>();
        services.AddSingleton<NotificationSettings>();
        services.AddSingleton<NotificationDelivery>();
        services.AddSingleton<IPaymentEventSubject, PaymentEventSubject>();

        if (mode != NotificationMode.Publisher)
            services.AddHostedService<NotificationWorker>();

        return services;
    }

    /// <summary>
    /// Adds a delivery channel and the observer that uses it. A new channel (for example email) is one class that
    /// implements <see cref="INotificationChannel"/>, one call to this method, and templates for it.
    /// </summary>
    public static IServiceCollection AddNotificationChannel<TChannel>(this IServiceCollection services)
        where TChannel : class, INotificationChannel
    {
        services.AddSingleton<TChannel>();
        services.AddSingleton<INotificationChannel>(sp => sp.GetRequiredService<TChannel>());
        services.AddSingleton<IPaymentEventObserver>(sp =>
            ActivatorUtilities.CreateInstance<ChannelNotificationObserver>(sp, sp.GetRequiredService<TChannel>().Name));
        return services;
    }
}
