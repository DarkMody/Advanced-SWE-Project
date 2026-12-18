using PayLink.Api.Modules.Audit;
using PayLink.Api.Modules.BillerCatalog;
using PayLink.Api.Modules.FeesAndCommissions;
using PayLink.Api.Persistence;
using PayLink.Tests.BillerIntegration;

namespace PayLink.Tests.Fees;

/// <summary>Fees and agent commission, with the promotion dates and the commission rate coming from configuration.</summary>
public sealed class FeeServiceTests
{
    private static readonly Guid ElectroCoBiller = Guid.Parse("22222222-2222-2222-2222-222222222201");
    private static readonly Guid ElectricityService = Guid.Parse("33333333-3333-3333-3333-333333333301");
    private static readonly Guid MobileService = Guid.Parse("33333333-3333-3333-3333-333333333303");

    private readonly InMemoryPayLinkStore _store = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));

    private FeeService Service() => new(_store, FeeCalculator.CreateDefault(), _clock);

    private async Task<BillerServiceItem> ServiceItemAsync(Guid id) => (await _store.GetServiceByIdAsync(id))!;

    private Task AddPromotionAsync(Guid billerId, DateTime start, DateTime end, bool active = true) =>
        _store.CreatePromotionAsync(
            new Promotion { Id = Guid.NewGuid(), BillerId = billerId, Name = "Test promotion", StartDateUtc = start, EndDateUtc = end, IsActive = active },
            new AuditRecord { Id = Guid.NewGuid(), ActorType = "Admin", Action = "PromotionCreated", EntityType = "Promotion", EntityId = "test", Reason = "test", OccurredAtUtc = DateTime.UtcNow });

    [Fact]
    public async Task CustomerPayment_PaysTheServiceFee_AndNoCommissionIsCreated()
    {
        var quote = await Service().QuoteAsync(await ServiceItemAsync(ElectricityService), 350m, paidByAgent: false, default);

        Assert.Equal(2.50m, quote.Fee);
        Assert.Equal(0m, quote.AgentCommission);
        Assert.False(quote.PromotionApplied);
    }

    [Fact]
    public async Task AgentPayment_EarnsFortyPercentOfTheFee()
    {
        var quote = await Service().QuoteAsync(await ServiceItemAsync(ElectricityService), 350m, paidByAgent: true, default);

        Assert.Equal(2.50m, quote.Fee);
        Assert.Equal(1.00m, quote.AgentCommission); // 40% of 2.50
    }

    [Fact]
    public async Task AgentCommission_FollowsTheMobileTopUpPercentageFee()
    {
        var quote = await Service().QuoteAsync(await ServiceItemAsync(MobileService), 333.33m, paidByAgent: true, default);

        Assert.Equal(5.00m, quote.Fee);
        Assert.Equal(2.00m, quote.AgentCommission);
    }

    [Fact]
    public async Task PromotionPeriod_MakesTheFeeAndTheCommissionZero_ForThatBillerOnly()
    {
        await AddPromotionAsync(ElectroCoBiller, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc));

        var electricity = await Service().QuoteAsync(await ServiceItemAsync(ElectricityService), 350m, paidByAgent: true, default);
        var water = await Service().QuoteAsync(await ServiceItemAsync(Guid.Parse("33333333-3333-3333-3333-333333333302")), 350m, paidByAgent: true, default);

        Assert.Equal(0m, electricity.Fee);
        Assert.Equal(0m, electricity.AgentCommission);
        Assert.True(electricity.PromotionApplied);
        Assert.Equal(2.50m, water.Fee); // another biller: unchanged
    }

    [Fact]
    public async Task Promotion_StartsAndEndsOnItsConfiguredDates()
    {
        await AddPromotionAsync(ElectroCoBiller, new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc));
        var service = await ServiceItemAsync(ElectricityService);

        Assert.Equal(2.50m, (await Service().QuoteAsync(service, 100m, false, default)).Fee); // 10 Dec: before
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(0m, (await Service().QuoteAsync(service, 100m, false, default)).Fee);    // 11 Dec: during
        _clock.Advance(TimeSpan.FromDays(2));
        Assert.Equal(2.50m, (await Service().QuoteAsync(service, 100m, false, default)).Fee); // 13 Dec: after
    }

    [Fact]
    public async Task DisabledPromotion_DoesNotApply()
    {
        await AddPromotionAsync(ElectroCoBiller, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc), active: false);

        var quote = await Service().QuoteAsync(await ServiceItemAsync(ElectricityService), 100m, false, default);

        Assert.Equal(2.50m, quote.Fee);
    }

    [Fact]
    public async Task CommissionRate_IsConfiguration_AdminCanChangeIt()
    {
        var current = (await _store.GetSystemConfigAsync(FeeService.AgentCommissionRateKey))!;
        var audit = new AuditRecord { Id = Guid.NewGuid(), ActorType = "Admin", Action = "ConfigUpdated", EntityType = "SystemConfiguration", EntityId = current.ConfigKey, Reason = "test", OccurredAtUtc = DateTime.UtcNow };
        var updated = await _store.UpdateSystemConfigAsync(FeeService.AgentCommissionRateKey, "0.50", current.Version, audit, DateTime.UtcNow);
        Assert.True(updated.IsSuccess);

        var quote = await Service().QuoteAsync(await ServiceItemAsync(ElectricityService), 350m, paidByAgent: true, default);

        Assert.Equal(1.25m, quote.AgentCommission); // 50% of 2.50
    }

    [Fact]
    public void Commission_IsRoundedToTwoDecimals() =>
        Assert.Equal(0.60m, FeeService.CalculateCommission(1.50m, 0.40m));
}
