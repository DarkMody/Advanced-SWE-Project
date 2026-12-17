using Microsoft.Extensions.DependencyInjection.Extensions;
using PayLink.Api.BillerIntegration.Callbacks;
using PayLink.Api.BillerIntegration.Configuration;
using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Gateway;
using PayLink.Api.BillerIntegration.Ports;
using PayLink.Api.BillerIntegration.Reconciliation;
using PayLink.Api.BillerIntegration.Requery;

namespace PayLink.Api.BillerIntegration;

public static class BillerIntegrationModule
{
    /// <summary>
    /// Registers the Biller Integration module. Every <see cref="IBillerAdapter"/> and <see cref="ISettlementSource"/>
    /// class in this assembly is found automatically, so a new biller is a new folder under Adapters/ plus a
    /// "Billers:CODE" configuration section.
    /// <para>
    /// The callback and reconciliation endpoints are controllers: call <c>AddControllers()</c> and <c>MapControllers()</c> in Program.cs.
    /// They (and the re-query) need the ports in Ports/, Callbacks/, Requery/ and Reconciliation/ to be implemented by
    /// Payment Processing and the data layer; until then placeholders throw <see cref="PortNotImplementedException"/>.
    /// </para>
    /// </summary>
    public static IServiceCollection AddBillerIntegration(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient();
        services.AddSingleton<IBillerRegistry>(new ConfigurationBillerRegistry(configuration.GetSection("Billers")));

        var types = typeof(IBillerAdapter).Assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false });
        foreach (var type in types)
        {
            if (typeof(IBillerAdapter).IsAssignableFrom(type))
                services.AddSingleton(typeof(IBillerAdapter), type);
            if (typeof(ISettlementSource).IsAssignableFrom(type))
                services.AddSingleton(typeof(ISettlementSource), type);
        }

        services.AddSingleton<IBillerAdapterFactory, BillerAdapterFactory>();
        services.AddSingleton<IBillerGateway, BillerGateway>();

        // The retry rules are needed by Payment Processing too (RetryPolicy.FirstQueryAt), so they are always registered.
        services.AddSingleton(RetryPolicy.FromConfiguration(configuration.GetSection("Requery")));

        // Placeholders for the ports the other modules implement. A real implementation registered with AddScoped
        // (before or after this call) replaces them; until then they throw a clear PortNotImplementedException.
        services.TryAddScoped<IPaymentOutcomeHandler, UnimplementedPaymentOutcomeHandler>();
        services.TryAddScoped<IUnknownPaymentStore, UnimplementedUnknownPaymentStore>();
        services.TryAddScoped<IBillerCallbackLog, UnimplementedBillerCallbackLog>();
        services.TryAddScoped<IReconciliationPaymentReader, UnimplementedReconciliationPaymentReader>();
        services.TryAddScoped<IReconciliationStore, UnimplementedReconciliationStore>();

        // Scoped: they use the ports, which are usually scoped (database).
        services.AddScoped<BillerCallbackService>();
        services.AddScoped<IRequeryCommandFactory, RequeryCommandFactory>();
        services.AddScoped<RequeryRunner>();
        services.AddScoped<ReconciliationService>();
        return services;
    }

    /// <summary>Starts the re-query poller and the nightly reconciliation. Call it once the ports are implemented, or the app fails when they first run.</summary>
    public static IServiceCollection AddBillerBackgroundJobs(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(configuration.GetSection("Requery").Get<RequeryOptions>() ?? new RequeryOptions());
        services.AddSingleton(configuration.GetSection("Reconciliation").Get<ReconciliationOptions>() ?? new ReconciliationOptions());
        services.AddHostedService<RequeryBackgroundService>();
        services.AddHostedService<ReconciliationBackgroundService>();
        return services;
    }
}
