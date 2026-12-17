using PayLink.Api.Modules.BillerCatalog;
using PayLink.Api.Shared;

namespace PayLink.Tests;

public sealed class BillerCatalogAndConfigTests
{
    [Fact]
    public async Task PublicCatalog_ReturnsActiveBillersAndSchemas_AndHidesDisabledBillers()
    {
        var ctx = new PayLinkTestContext();

        var active = await ctx.CatalogService.GetActiveBillersAsync();
        Assert.Contains(active, b => b.Code == "ELECTROCO");
        Assert.Contains(active, b => b.Code == "AQUACO");
        Assert.Contains(active, b => b.Code == "TOPUPNET");

        var aqua = active.First(b => b.Code == "AQUACO");
        Assert.NotEmpty(aqua.Services);
        Assert.Contains("subscriber_number", aqua.Services[0].RequiredFieldsSchema);

        // Disable AquaCo
        var disable = await ctx.CatalogService.SetBillerStatusAsync(
            aqua.Id,
            new SetStatusRequest(false, "AquaCo maintenance window"),
            PayLinkTestContext.AdminActor);
        Assert.True(disable.IsSuccess);

        var afterDisable = await ctx.CatalogService.GetActiveBillersAsync();
        Assert.DoesNotContain(afterDisable, b => b.Code == "AQUACO");
        Assert.Contains(afterDisable, b => b.Code == "ELECTROCO");

        // Admin still sees disabled billers
        var adminView = await ctx.CatalogService.GetAllBillersForAdminAsync(PayLinkTestContext.AdminActor);
        Assert.Contains(adminView.Value!, b => b.Code == "AQUACO" && !b.IsActive);
    }

    [Fact]
    public async Task AdminCatalogMutations_RequireAdminRole_AndValidateInputs()
    {
        var ctx = new PayLinkTestContext();
        var customerActor = new RequestActor(Guid.NewGuid(), "Customer", "Customer");

        var forbidden = await ctx.CatalogService.CreateBillerAsync(
            new CreateBillerRequest("GASCO", "GasCo", "REST_JSON", "Add gas"),
            customerActor);
        Assert.False(forbidden.IsSuccess);
        Assert.Equal(403, forbidden.HttpStatus);

        var createdBiller = await ctx.CatalogService.CreateBillerAsync(
            new CreateBillerRequest("GASCO", "GasCo Utilities", "REST_JSON", "Onboard GasCo"),
            PayLinkTestContext.AdminActor);
        Assert.True(createdBiller.IsSuccess);
        Assert.Equal(201, createdBiller.HttpStatus);

        var badJsonService = await ctx.CatalogService.CreateServiceAsync(
            createdBiller.Value!.Id,
            new CreateServiceRequest("Gas Bill", "Gas", "{not-json", 10m, 5000m, "Add service"),
            PayLinkTestContext.AdminActor);
        Assert.False(badJsonService.IsSuccess);
        Assert.Equal(400, badJsonService.HttpStatus);

        var createdService = await ctx.CatalogService.CreateServiceAsync(
            createdBiller.Value.Id,
            new CreateServiceRequest("Gas Bill", "Gas", "[{\"name\":\"meterNo\",\"required\":true}]", 10m, 5000m, "Add gas bill service"),
            PayLinkTestContext.AdminActor);
        Assert.True(createdService.IsSuccess);

        var updatedBiller = await ctx.CatalogService.UpdateBillerAsync(
            createdBiller.Value.Id,
            new UpdateBillerRequest("GasCo Egypt", "REST_JSON", "Rename biller"),
            PayLinkTestContext.AdminActor);
        Assert.True(updatedBiller.IsSuccess);
        Assert.Equal("GasCo Egypt", updatedBiller.Value!.Name);

        var updatedService = await ctx.CatalogService.UpdateServiceAsync(
            createdService.Value!.Id,
            new UpdateServiceRequest("Natural Gas Bill", "Gas", "[{\"name\":\"meterNo\",\"required\":true}]", 10m, 8000m, "Raise max"),
            PayLinkTestContext.AdminActor);
        Assert.True(updatedService.IsSuccess);
        Assert.Equal(8000m, updatedService.Value!.MaxAmount);

        var disabledService = await ctx.CatalogService.SetServiceStatusAsync(
            createdService.Value.Id,
            new SetStatusRequest(false, "Temporarily disabled"),
            PayLinkTestContext.AdminActor);
        Assert.True(disabledService.IsSuccess);
        Assert.False(disabledService.Value!.IsActive);

        var byCode = await ctx.CatalogService.GetServicesByBillerCodeAsync("ELECTROCO");
        Assert.True(byCode.IsSuccess);
        Assert.NotEmpty(byCode.Value!);

        var limits = await ctx.CatalogService.GetPaymentLimitsAsync();
        Assert.True(limits.IsSuccess);
        Assert.Equal(2, limits.Value!.Count);
    }

    [Fact]
    public async Task ConfigUpdates_EnforceOptimisticConcurrencyAndValidation()
    {
        var ctx = new PayLinkTestContext();

        // Invalid: Basic daily limit > Verified daily limit (30,000)
        var invalidLimit = await ctx.CatalogService.UpdatePaymentLimitAsync(
            "Basic",
            new UpdatePaymentLimitRequest(5m, 10000m, 35000m, 1, "Invalid test"),
            PayLinkTestContext.AdminActor);
        Assert.False(invalidLimit.IsSuccess);
        Assert.Equal(400, invalidLimit.HttpStatus);

        // Valid update with Version = 1 -> becomes Version 2
        var validUpdate = await ctx.CatalogService.UpdatePaymentLimitAsync(
            "Basic",
            new UpdatePaymentLimitRequest(5m, 10000m, 7500m, 1, "Ramadan limit boost"),
            PayLinkTestContext.AdminActor);
        Assert.True(validUpdate.IsSuccess);
        Assert.Equal(2, validUpdate.Value!.Version);

        // Stale Version = 1 must return 409 Conflict
        var staleUpdate = await ctx.CatalogService.UpdatePaymentLimitAsync(
            "Basic",
            new UpdatePaymentLimitRequest(5m, 10000m, 6000m, 1, "Stale edit"),
            PayLinkTestContext.AdminActor);
        Assert.False(staleUpdate.IsSuccess);
        Assert.Equal(409, staleUpdate.HttpStatus);
        Assert.Equal("ConcurrencyConflict", staleUpdate.ErrorCode);

        // Fee rule versioned update + conflict
        var serviceId = Guid.Parse("33333333-3333-3333-3333-333333333301");
        var feeOk = await ctx.CatalogService.UpdateFeeRuleAsync(
            serviceId,
            new UpdateFeeRuleRequest("Fixed", 3.00m, null, null, null, null, null, 1, "Tariff adjustment"),
            PayLinkTestContext.AdminActor);
        Assert.True(feeOk.IsSuccess);
        Assert.Equal(2, feeOk.Value!.Version);

        var feeStale = await ctx.CatalogService.UpdateFeeRuleAsync(
            serviceId,
            new UpdateFeeRuleRequest("Fixed", 4.00m, null, null, null, null, null, 1, "Stale fee edit"),
            PayLinkTestContext.AdminActor);
        Assert.False(feeStale.IsSuccess);
        Assert.Equal(409, feeStale.HttpStatus);

        // Promotion date validation + creation
        var electroId = Guid.Parse("22222222-2222-2222-2222-222222222201");
        var badPromo = await ctx.CatalogService.CreatePromotionAsync(
            new UpsertPromotionRequest(electroId, "Bad Promo", DateTime.UtcNow.AddDays(5), DateTime.UtcNow, true, "Test"),
            PayLinkTestContext.AdminActor);
        Assert.False(badPromo.IsSuccess);
        Assert.Equal(400, badPromo.HttpStatus);

        var goodPromo = await ctx.CatalogService.CreatePromotionAsync(
            new UpsertPromotionRequest(electroId, "Zero Fee Week", DateTime.UtcNow, DateTime.UtcNow.AddDays(7), true, "Launch promo"),
            PayLinkTestContext.AdminActor);
        Assert.True(goodPromo.IsSuccess);
        Assert.Equal(201, goodPromo.HttpStatus);

        // System configuration update + conflict
        var cfgOk = await ctx.CatalogService.UpdateSystemConfigAsync(
            "BillerTimeoutSeconds",
            new UpdateSystemConfigRequest("12", 1, "Temporary biller latency allowance"),
            PayLinkTestContext.AdminActor);
        Assert.True(cfgOk.IsSuccess);
        Assert.Equal(2, cfgOk.Value!.Version);

        var cfgStale = await ctx.CatalogService.UpdateSystemConfigAsync(
            "BillerTimeoutSeconds",
            new UpdateSystemConfigRequest("15", 1, "Stale"),
            PayLinkTestContext.AdminActor);
        Assert.False(cfgStale.IsSuccess);
        Assert.Equal(409, cfgStale.HttpStatus);
    }
}
