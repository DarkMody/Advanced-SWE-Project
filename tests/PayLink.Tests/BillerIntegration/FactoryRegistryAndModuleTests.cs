using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PayLink.Api.BillerIntegration.Callbacks;
using PayLink.Api.BillerIntegration;
using PayLink.Api.BillerIntegration.Adapters.ElectroCo;
using PayLink.Api.BillerIntegration.Configuration;
using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Gateway;
using PayLink.Api.BillerIntegration.Ports;
using PayLink.Api.BillerIntegration.Reconciliation;
using PayLink.Api.BillerIntegration.Requery;

namespace PayLink.Tests.BillerIntegration;

public class FactoryTests
{
    [Fact]
    public void Create_FindsTheAdapter_IgnoringCase()
    {
        var adapter = new FakeAdapter("ELECTROCO");

        Assert.Same(adapter, new BillerAdapterFactory([adapter]).Create("electroco"));
    }

    [Fact]
    public void Create_UnknownCode_Throws()
    {
        Assert.Throws<UnknownBillerException>(() => new BillerAdapterFactory([new FakeAdapter("ELECTROCO")]).Create("NOPE"));
    }

    [Fact]
    public void TwoAdaptersWithTheSameCode_FailAtStartup()
    {
        Assert.Throws<InvalidOperationException>(() => new BillerAdapterFactory([new FakeAdapter("ELECTROCO"), new FakeAdapter("electroco")]));
    }
}

public class ConfigurationBillerRegistryTests
{
    private static ConfigurationBillerRegistry Registry(Dictionary<string, string?> values) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    [Fact]
    public void Get_ReadsSettings_NormalisesTheBaseUrl_AndDefaultsTheTimeoutTo10Seconds()
    {
        var settings = Registry(new() { ["ELECTROCO:Protocol"] = "REST_JSON", ["ELECTROCO:BaseUrl"] = "http://electroco:8080/mock" }).Get("electroco");

        Assert.Equal("ELECTROCO", settings.Code);
        Assert.Equal("REST_JSON", settings.Protocol);
        Assert.Equal("http://electroco:8080/mock/", settings.BaseUrl.ToString());
        Assert.Equal(TimeSpan.FromSeconds(10), settings.Timeout);
    }

    [Fact]
    public void Get_ReadsTimeoutAndExtra()
    {
        var settings = Registry(new()
        {
            ["X:Protocol"] = "REST_JSON",
            ["X:BaseUrl"] = "http://x.test",
            ["X:TimeoutSeconds"] = "2.5",
            ["X:Extra:ApiVersion"] = "v2"
        }).Get("X");

        Assert.Equal(TimeSpan.FromSeconds(2.5), settings.Timeout);
        Assert.Equal("v2", settings.Extra["ApiVersion"]);
    }

    [Fact]
    public void Get_UnknownBiller_Throws()
    {
        Assert.Throws<UnknownBillerException>(() => Registry([]).Get("NOPE"));
    }

    [Theory]
    [InlineData(null, "http://x.test", null)]          // no protocol
    [InlineData("REST_JSON", null, null)]              // no base url
    [InlineData("REST_JSON", "not a url", null)]       // bad base url
    [InlineData("REST_JSON", "ftp://x.test", null)]    // not http(s)
    [InlineData("REST_JSON", "http://x.test", "0")]    // bad timeout
    [InlineData("REST_JSON", "http://x.test", "abc")]  // bad timeout
    public void Get_InvalidSettings_Throw(string? protocol, string? baseUrl, string? timeout)
    {
        var values = new Dictionary<string, string?> { ["X:Protocol"] = protocol, ["X:BaseUrl"] = baseUrl, ["X:TimeoutSeconds"] = timeout, ["X:Extra:Marker"] = "1" };

        Assert.Throws<BillerConfigurationException>(() => Registry(values).Get("X"));
    }
}

public class BillerIntegrationModuleTests
{
    [Fact]
    public void AddBillerIntegration_FindsAdaptersAutomatically_AndResolvesTheGateway()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Billers:ELECTROCO:Protocol"] = "REST_JSON",
            ["Billers:ELECTROCO:BaseUrl"] = "http://electroco.test"
        }).Build();

        using var provider = new ServiceCollection()
            .AddLogging()
            .AddBillerIntegration(configuration)
            .BuildServiceProvider();

        Assert.IsType<ElectroCoAdapter>(provider.GetRequiredService<IBillerAdapterFactory>().Create("ELECTROCO"));
        Assert.NotNull(provider.GetRequiredService<IBillerGateway>());
    }

    [Fact]
    public void TheContainerValidatesAtStartup_EvenBeforeThePortsAreImplemented()
    {
        // ASP.NET Core does this in the Development environment: a missing dependency fails the start of the application.
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        var services = new ServiceCollection().AddLogging().AddBillerIntegration(configuration);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<BillerCallbackService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ReconciliationService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<RequeryRunner>());
    }

    [Fact]
    public async Task APortThatIsNotImplementedYet_SaysSo()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        using var provider = new ServiceCollection().AddLogging().AddBillerIntegration(configuration).BuildServiceProvider();
        using var scope = provider.CreateScope();

        var handler = scope.ServiceProvider.GetRequiredService<IPaymentOutcomeHandler>();

        var error = await Assert.ThrowsAsync<PortNotImplementedException>(() =>
            handler.ApplyAsync("P1", BillerPaymentResult.Confirmed("B-1"), OutcomeSource.Callback, CancellationToken.None));
        Assert.Contains("IPaymentOutcomeHandler", error.Message);
    }

    [Fact]
    public void ARealImplementation_ReplacesThePlaceholder_WhetherRegisteredBeforeOrAfter()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        var before = new ServiceCollection().AddLogging();
        before.AddScoped<IPaymentOutcomeHandler, RealHandler>();
        before.AddBillerIntegration(configuration);
        var after = new ServiceCollection().AddLogging().AddBillerIntegration(configuration);
        after.AddScoped<IPaymentOutcomeHandler, RealHandler>();

        foreach (var services in new[] { before, after })
        {
            using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            Assert.IsType<RealHandler>(scope.ServiceProvider.GetRequiredService<IPaymentOutcomeHandler>());
        }
    }

    private sealed class RealHandler : IPaymentOutcomeHandler
    {
        public Task<OutcomeApplication> ApplyAsync(string paymentReference, BillerPaymentResult result, OutcomeSource source, CancellationToken ct) =>
            Task.FromResult(OutcomeApplication.Applied);
    }

    [Fact]
    public void AddBillerIntegration_FindsEveryAdapterAndSettlementSource_InTheAdapterFolders()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        using var provider = new ServiceCollection().AddLogging().AddBillerIntegration(configuration).BuildServiceProvider();

        Assert.Equal(["AQUACO", "ELECTROCO", "TOPUPNET"], provider.GetServices<IBillerAdapter>().Select(a => a.BillerCode).Order().ToArray());
        Assert.Equal(["AQUACO", "ELECTROCO", "TOPUPNET"], provider.GetServices<ISettlementSource>().Select(s => s.BillerCode).Order().ToArray());
        Assert.NotNull(provider.GetRequiredService<RetryPolicy>());
    }
}
