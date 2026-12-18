using PayLink.Api.Shared;

namespace PayLink.Api.Modules.BillerCatalog;

public interface IBillerCatalogService
{
    Task<IReadOnlyList<Biller>> GetActiveBillersAsync(CancellationToken ct = default);

    Task<OperationResult<IReadOnlyList<Biller>>> GetAllBillersForAdminAsync(
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<IReadOnlyList<BillerServiceItem>>> GetServicesByBillerCodeAsync(
        string billerCode,
        bool includeInactive = false,
        CancellationToken ct = default);

    Task<OperationResult<Biller>> CreateBillerAsync(
        CreateBillerRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<Biller>> UpdateBillerAsync(
        Guid billerId,
        UpdateBillerRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<Biller>> SetBillerStatusAsync(
        Guid billerId,
        SetStatusRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<BillerServiceItem>> CreateServiceAsync(
        Guid billerId,
        CreateServiceRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<BillerServiceItem>> UpdateServiceAsync(
        Guid serviceId,
        UpdateServiceRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<BillerServiceItem>> SetServiceStatusAsync(
        Guid serviceId,
        SetStatusRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<IReadOnlyList<PaymentLimit>>> GetPaymentLimitsAsync(CancellationToken ct = default);

    Task<OperationResult<PaymentLimit>> UpdatePaymentLimitAsync(
        string verificationLevel,
        UpdatePaymentLimitRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<FeeRule>> UpdateFeeRuleAsync(
        Guid serviceId,
        UpdateFeeRuleRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<Promotion>> CreatePromotionAsync(
        UpsertPromotionRequest request,
        RequestActor actor,
        CancellationToken ct = default);

    Task<OperationResult<SystemConfigurationItem>> UpdateSystemConfigAsync(
        string configKey,
        UpdateSystemConfigRequest request,
        RequestActor actor,
        CancellationToken ct = default);
}
