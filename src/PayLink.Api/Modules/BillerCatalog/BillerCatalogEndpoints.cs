using PayLink.Api.Endpoints;
using PayLink.Api.Persistence;

namespace PayLink.Api.Modules.BillerCatalog;

public static class BillerCatalogEndpoints
{
    public static void MapBillerCatalogEndpoints(this IEndpointRouteBuilder app)
    {
        var publicGroup = app.MapGroup("/api/v1").WithTags("Biller Catalog");

        publicGroup.MapGet("/billers", async (IBillerCatalogService service, CancellationToken ct) =>
            Results.Ok(await service.GetActiveBillersAsync(ct)))
        .WithSummary("List active billers, their active services, and required input schemas")
        .Produces<IReadOnlyList<Biller>>(200);

        publicGroup.MapGet("/billers/{code}/services", async (string code, IBillerCatalogService service, CancellationToken ct) =>
            EndpointHelpers.ToHttpResult(await service.GetServicesByBillerCodeAsync(code, includeInactive: false, ct)))
        .WithSummary("List active services and input field schemas for a biller")
        .Produces<IReadOnlyList<BillerServiceItem>>(200)
        .Produces<ApiErrorResponse>(404);

        publicGroup.MapGet("/limits", async (IBillerCatalogService service, CancellationToken ct) =>
            EndpointHelpers.ToHttpResult(await service.GetPaymentLimitsAsync(ct)))
        .WithSummary("View configured payment and daily limits per verification level")
        .Produces<IReadOnlyList<PaymentLimit>>(200);

        var adminGroup = app.MapGroup("/api/v1/admin").WithTags("Admin Catalog & Configuration");

        adminGroup.MapGet("/billers", async (HttpContext http, IPayLinkStore store, IBillerCatalogService service, CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.GetAllBillersForAdminAsync(actor, ct));
        })
        .WithSummary("List all billers including disabled ones (Admin)")
        .Produces<IReadOnlyList<Biller>>(200)
        .Produces<ApiErrorResponse>(403);

        adminGroup.MapPost("/billers", async (CreateBillerRequest request, HttpContext http, IPayLinkStore store, IBillerCatalogService service, CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.CreateBillerAsync(request, actor, ct));
        })
        .WithSummary("Create a new biller (Admin)")
        .Produces<Biller>(201)
        .Produces<ApiErrorResponse>(400)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(409);

        adminGroup.MapPut("/billers/{billerId:guid}", async (Guid billerId, UpdateBillerRequest request, HttpContext http, IPayLinkStore store, IBillerCatalogService service, CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.UpdateBillerAsync(billerId, request, actor, ct));
        })
        .WithSummary("Update biller details (Admin)")
        .Produces<Biller>(200)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(404);

        adminGroup.MapPatch("/billers/{billerId:guid}/status", async (Guid billerId, SetStatusRequest request, HttpContext http, IPayLinkStore store, IBillerCatalogService service, CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.SetBillerStatusAsync(billerId, request, actor, ct));
        })
        .WithSummary("Enable or disable a biller (Admin)")
        .Produces<Biller>(200)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(404);

        adminGroup.MapPost("/billers/{billerId:guid}/services", async (Guid billerId, CreateServiceRequest request, HttpContext http, IPayLinkStore store, IBillerCatalogService service, CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.CreateServiceAsync(billerId, request, actor, ct));
        })
        .WithSummary("Add a service to a biller (Admin)")
        .Produces<BillerServiceItem>(201)
        .Produces<ApiErrorResponse>(400)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(404);

        adminGroup.MapPut("/services/{serviceId:guid}", async (Guid serviceId, UpdateServiceRequest request, HttpContext http, IPayLinkStore store, IBillerCatalogService service, CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.UpdateServiceAsync(serviceId, request, actor, ct));
        })
        .WithSummary("Update an existing biller service (Admin)")
        .Produces<BillerServiceItem>(200)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(404);

        adminGroup.MapPatch("/services/{serviceId:guid}/status", async (Guid serviceId, SetStatusRequest request, HttpContext http, IPayLinkStore store, IBillerCatalogService service, CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.SetServiceStatusAsync(serviceId, request, actor, ct));
        })
        .WithSummary("Enable or disable a biller service (Admin)")
        .Produces<BillerServiceItem>(200)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(404);

        adminGroup.MapPut("/limits/{verificationLevel}", async (string verificationLevel, UpdatePaymentLimitRequest request, HttpContext http, IPayLinkStore store, IBillerCatalogService service, CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.UpdatePaymentLimitAsync(verificationLevel, request, actor, ct));
        })
        .WithSummary("Update single-payment and daily limits for Basic or Verified accounts without redeploying (Admin)")
        .Produces<PaymentLimit>(200)
        .Produces<ApiErrorResponse>(400)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(409);

        adminGroup.MapPut("/services/{serviceId:guid}/fee-rule", async (Guid serviceId, UpdateFeeRuleRequest request, HttpContext http, IPayLinkStore store, IBillerCatalogService service, CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.UpdateFeeRuleAsync(serviceId, request, actor, ct));
        })
        .WithSummary("Create a new versioned active fee rule for a service without redeploying (Admin)")
        .Produces<FeeRule>(200)
        .Produces<ApiErrorResponse>(400)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(409);

        adminGroup.MapPost("/promotions", async (UpsertPromotionRequest request, HttpContext http, IPayLinkStore store, IBillerCatalogService service, CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.CreatePromotionAsync(request, actor, ct));
        })
        .WithSummary("Create a promotion period for a biller (Admin)")
        .Produces<Promotion>(201)
        .Produces<ApiErrorResponse>(400)
        .Produces<ApiErrorResponse>(403);

        adminGroup.MapPut("/config/{configKey}", async (string configKey, UpdateSystemConfigRequest request, HttpContext http, IPayLinkStore store, IBillerCatalogService service, CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.UpdateSystemConfigAsync(configKey, request, actor, ct));
        })
        .WithSummary("Update a runtime system configuration parameter with optimistic concurrency (Admin)")
        .Produces<SystemConfigurationItem>(200)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(404)
        .Produces<ApiErrorResponse>(409);
    }
}
