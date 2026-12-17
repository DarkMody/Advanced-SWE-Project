using System.Text.Json;
using PayLink.Api.Modules.Audit;
using PayLink.Api.Persistence;
using PayLink.Api.Shared;

namespace PayLink.Api.Modules.BillerCatalog;

public sealed class BillerCatalogService(IPayLinkStore store, IAuditService auditService) : IBillerCatalogService
{
    public Task<IReadOnlyList<Biller>> GetActiveBillersAsync(CancellationToken ct = default) =>
        store.GetBillersAsync(includeInactive: false, ct);

    public async Task<OperationResult<IReadOnlyList<Biller>>> GetAllBillersForAdminAsync(RequestActor actor, CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "ListAllBillers", "Biller", "all", ct, "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<IReadOnlyList<Biller>>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }
        return OperationResult<IReadOnlyList<Biller>>.Ok(await store.GetBillersAsync(includeInactive: true, ct));
    }

    public async Task<OperationResult<IReadOnlyList<BillerServiceItem>>> GetServicesByBillerCodeAsync(
        string billerCode,
        bool includeInactive = false,
        CancellationToken ct = default)
    {
        var biller = await store.GetBillerByCodeAsync(billerCode, ct);
        if (biller is null || (!includeInactive && !biller.IsActive))
        {
            return OperationResult<IReadOnlyList<BillerServiceItem>>.Fail("BillerNotFound", $"Active biller '{billerCode}' not found.", 404);
        }

        var services = includeInactive ? biller.Services : biller.Services.Where(s => s.IsActive).ToList();
        return OperationResult<IReadOnlyList<BillerServiceItem>>.Ok(services);
    }

    public async Task<OperationResult<Biller>> CreateBillerAsync(CreateBillerRequest request, RequestActor actor, CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "CreateBiller", "Biller", request.Code ?? "new", ct, "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<Biller>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }
        if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.ProtocolType) || string.IsNullOrWhiteSpace(request.Reason))
        {
            return OperationResult<Biller>.Fail("ValidationError", "Code, Name, ProtocolType, and Reason are required.", 400);
        }

        var now = DateTime.UtcNow;
        var biller = new Biller
        {
            Id = Guid.NewGuid(),
            Code = request.Code.Trim().ToUpperInvariant(),
            Name = request.Name.Trim(),
            ProtocolType = request.ProtocolType.Trim(),
            IsActive = true,
            CreatedAtUtc = now
        };
        var audit = new AuditRecord
        {
            Id = Guid.NewGuid(),
            ActorUserId = actor.UserId,
            ActorType = actor.ActorType,
            Action = "BillerCreated",
            EntityType = "Biller",
            EntityId = biller.Id.ToString(),
            NewValueJson = JsonSerializer.Serialize(biller),
            Reason = request.Reason.Trim(),
            OccurredAtUtc = now
        };

        return await store.CreateBillerAsync(biller, audit, ct);
    }

    public async Task<OperationResult<Biller>> UpdateBillerAsync(Guid billerId, UpdateBillerRequest request, RequestActor actor, CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "UpdateBiller", "Biller", billerId.ToString(), ct, "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<Biller>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }
        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.ProtocolType) || string.IsNullOrWhiteSpace(request.Reason))
        {
            return OperationResult<Biller>.Fail("ValidationError", "Name, ProtocolType, and Reason are required.", 400);
        }

        var existing = await store.GetBillerByIdAsync(billerId, ct);
        if (existing is null)
        {
            return OperationResult<Biller>.Fail("BillerNotFound", "Biller not found.", 404);
        }

        var updated = existing with { Name = request.Name.Trim(), ProtocolType = request.ProtocolType.Trim() };
        var audit = new AuditRecord
        {
            Id = Guid.NewGuid(),
            ActorUserId = actor.UserId,
            ActorType = actor.ActorType,
            Action = "BillerUpdated",
            EntityType = "Biller",
            EntityId = billerId.ToString(),
            OldValueJson = JsonSerializer.Serialize(new { existing.Name, existing.ProtocolType }),
            NewValueJson = JsonSerializer.Serialize(new { updated.Name, updated.ProtocolType }),
            Reason = request.Reason.Trim(),
            OccurredAtUtc = DateTime.UtcNow
        };
        return await store.UpdateBillerAsync(updated, audit, ct);
    }

    public async Task<OperationResult<Biller>> SetBillerStatusAsync(Guid billerId, SetStatusRequest request, RequestActor actor, CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "SetBillerStatus", "Biller", billerId.ToString(), ct, "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<Biller>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return OperationResult<Biller>.Fail("ValidationError", "Reason is required.", 400);
        }

        var existing = await store.GetBillerByIdAsync(billerId, ct);
        if (existing is null)
        {
            return OperationResult<Biller>.Fail("BillerNotFound", "Biller not found.", 404);
        }

        var updated = existing with { IsActive = request.IsActive };
        var audit = new AuditRecord
        {
            Id = Guid.NewGuid(),
            ActorUserId = actor.UserId,
            ActorType = actor.ActorType,
            Action = request.IsActive ? "BillerEnabled" : "BillerDisabled",
            EntityType = "Biller",
            EntityId = billerId.ToString(),
            OldValueJson = JsonSerializer.Serialize(new { existing.IsActive }),
            NewValueJson = JsonSerializer.Serialize(new { updated.IsActive }),
            Reason = request.Reason.Trim(),
            OccurredAtUtc = DateTime.UtcNow
        };
        return await store.UpdateBillerAsync(updated, audit, ct);
    }

    public async Task<OperationResult<BillerServiceItem>> CreateServiceAsync(Guid billerId, CreateServiceRequest request, RequestActor actor, CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "CreateService", "Service", billerId.ToString(), ct, "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<BillerServiceItem>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }
        var validationError = ValidateServiceFields(request.Name, request.ServiceType, request.RequiredFieldsSchema, request.MinAmount, request.MaxAmount, request.Reason);
        if (validationError is not null)
        {
            return OperationResult<BillerServiceItem>.Fail("ValidationError", validationError, 400);
        }

        var service = new BillerServiceItem
        {
            Id = Guid.NewGuid(),
            BillerId = billerId,
            Name = request.Name.Trim(),
            ServiceType = request.ServiceType.Trim(),
            RequiredFieldsSchema = request.RequiredFieldsSchema.Trim(),
            MinAmount = request.MinAmount,
            MaxAmount = request.MaxAmount,
            IsActive = true
        };
        var audit = new AuditRecord
        {
            Id = Guid.NewGuid(),
            ActorUserId = actor.UserId,
            ActorType = actor.ActorType,
            Action = "ServiceCreated",
            EntityType = "Service",
            EntityId = service.Id.ToString(),
            NewValueJson = JsonSerializer.Serialize(service),
            Reason = request.Reason.Trim(),
            OccurredAtUtc = DateTime.UtcNow
        };
        return await store.CreateServiceAsync(service, audit, ct);
    }

    public async Task<OperationResult<BillerServiceItem>> UpdateServiceAsync(Guid serviceId, UpdateServiceRequest request, RequestActor actor, CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "UpdateService", "Service", serviceId.ToString(), ct, "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<BillerServiceItem>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }
        var validationError = ValidateServiceFields(request.Name, request.ServiceType, request.RequiredFieldsSchema, request.MinAmount, request.MaxAmount, request.Reason);
        if (validationError is not null)
        {
            return OperationResult<BillerServiceItem>.Fail("ValidationError", validationError, 400);
        }

        var existing = await store.GetServiceByIdAsync(serviceId, ct);
        if (existing is null)
        {
            return OperationResult<BillerServiceItem>.Fail("ServiceNotFound", "Service not found.", 404);
        }

        var updated = existing with
        {
            Name = request.Name.Trim(),
            ServiceType = request.ServiceType.Trim(),
            RequiredFieldsSchema = request.RequiredFieldsSchema.Trim(),
            MinAmount = request.MinAmount,
            MaxAmount = request.MaxAmount
        };
        var audit = new AuditRecord
        {
            Id = Guid.NewGuid(),
            ActorUserId = actor.UserId,
            ActorType = actor.ActorType,
            Action = "ServiceUpdated",
            EntityType = "Service",
            EntityId = serviceId.ToString(),
            OldValueJson = JsonSerializer.Serialize(existing),
            NewValueJson = JsonSerializer.Serialize(updated),
            Reason = request.Reason.Trim(),
            OccurredAtUtc = DateTime.UtcNow
        };
        return await store.UpdateServiceAsync(updated, audit, ct);
    }

    public async Task<OperationResult<BillerServiceItem>> SetServiceStatusAsync(Guid serviceId, SetStatusRequest request, RequestActor actor, CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "SetServiceStatus", "Service", serviceId.ToString(), ct, "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<BillerServiceItem>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return OperationResult<BillerServiceItem>.Fail("ValidationError", "Reason is required.", 400);
        }

        var existing = await store.GetServiceByIdAsync(serviceId, ct);
        if (existing is null)
        {
            return OperationResult<BillerServiceItem>.Fail("ServiceNotFound", "Service not found.", 404);
        }

        var updated = existing with { IsActive = request.IsActive };
        var audit = new AuditRecord
        {
            Id = Guid.NewGuid(),
            ActorUserId = actor.UserId,
            ActorType = actor.ActorType,
            Action = request.IsActive ? "ServiceEnabled" : "ServiceDisabled",
            EntityType = "Service",
            EntityId = serviceId.ToString(),
            OldValueJson = JsonSerializer.Serialize(new { existing.IsActive }),
            NewValueJson = JsonSerializer.Serialize(new { updated.IsActive }),
            Reason = request.Reason.Trim(),
            OccurredAtUtc = DateTime.UtcNow
        };
        return await store.UpdateServiceAsync(updated, audit, ct);
    }

    public async Task<OperationResult<IReadOnlyList<PaymentLimit>>> GetPaymentLimitsAsync(CancellationToken ct = default) =>
        OperationResult<IReadOnlyList<PaymentLimit>>.Ok(await store.GetPaymentLimitsAsync(ct));

    public async Task<OperationResult<PaymentLimit>> UpdatePaymentLimitAsync(
        string verificationLevel,
        UpdatePaymentLimitRequest request,
        RequestActor actor,
        CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "UpdatePaymentLimit", "PaymentLimit", verificationLevel, ct, "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<PaymentLimit>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return OperationResult<PaymentLimit>.Fail("ValidationError", "Reason is required.", 400);
        }
        if (request.MinPaymentAmount <= 0 || request.MaxPaymentAmount < request.MinPaymentAmount || request.DailyLimitAmount < request.MinPaymentAmount)
        {
            return OperationResult<PaymentLimit>.Fail("ValidationError", "Invalid limit range: require 0 < Min <= Max and DailyLimit >= Min.", 400);
        }

        var existing = await store.GetPaymentLimitByLevelAsync(verificationLevel, ct);
        if (existing is null)
        {
            return OperationResult<PaymentLimit>.Fail("LimitNotFound", $"Payment limit '{verificationLevel}' not found.", 404);
        }

        var audit = new AuditRecord
        {
            Id = Guid.NewGuid(),
            ActorUserId = actor.UserId,
            ActorType = actor.ActorType,
            Action = "PaymentLimitUpdated",
            EntityType = "PaymentLimit",
            EntityId = verificationLevel,
            OldValueJson = JsonSerializer.Serialize(existing),
            NewValueJson = JsonSerializer.Serialize(new { request.MinPaymentAmount, request.MaxPaymentAmount, request.DailyLimitAmount, Version = request.ExpectedVersion + 1 }),
            Reason = request.Reason.Trim(),
            OccurredAtUtc = DateTime.UtcNow
        };

        return await store.UpdatePaymentLimitAsync(
            verificationLevel,
            request.MinPaymentAmount,
            request.MaxPaymentAmount,
            request.DailyLimitAmount,
            request.ExpectedVersion,
            audit,
            ct);
    }

    public async Task<OperationResult<FeeRule>> UpdateFeeRuleAsync(
        Guid serviceId,
        UpdateFeeRuleRequest request,
        RequestActor actor,
        CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "UpdateFeeRule", "FeeRule", serviceId.ToString(), ct, "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<FeeRule>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }
        if (string.IsNullOrWhiteSpace(request.Reason) || string.IsNullOrWhiteSpace(request.CalculationType))
        {
            return OperationResult<FeeRule>.Fail("ValidationError", "CalculationType and Reason are required.", 400);
        }
        if ((request.FixedAmount ?? 0) < 0 || (request.MinFeeAmount ?? 0) < 0 || (request.TierThreshold ?? 0) < 0 ||
            (request.TierLowFee ?? 0) < 0 || (request.TierHighFee ?? 0) < 0 ||
            (request.PercentageRate.HasValue && (request.PercentageRate.Value < 0 || request.PercentageRate.Value > 1)))
        {
            return OperationResult<FeeRule>.Fail("ValidationError", "Fee rule amounts cannot be negative and percentage rate must be between 0 and 1.", 400);
        }

        return await store.UpdateFeeRuleAsync(serviceId, request, actor, DateTime.UtcNow, ct);
    }

    public async Task<OperationResult<Promotion>> CreatePromotionAsync(
        UpsertPromotionRequest request,
        RequestActor actor,
        CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "CreatePromotion", "Promotion", request.BillerId.ToString(), ct, "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<Promotion>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }
        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Reason))
        {
            return OperationResult<Promotion>.Fail("ValidationError", "Name and Reason are required.", 400);
        }
        if (request.EndDateUtc < request.StartDateUtc)
        {
            return OperationResult<Promotion>.Fail("ValidationError", "Promotion EndDateUtc cannot be before StartDateUtc.", 400);
        }

        var biller = await store.GetBillerByIdAsync(request.BillerId, ct);
        if (biller is null)
        {
            return OperationResult<Promotion>.Fail("BillerNotFound", "Biller not found.", 404);
        }

        var promotion = new Promotion
        {
            Id = Guid.NewGuid(),
            BillerId = request.BillerId,
            Name = request.Name.Trim(),
            StartDateUtc = DateTime.SpecifyKind(request.StartDateUtc, DateTimeKind.Utc),
            EndDateUtc = DateTime.SpecifyKind(request.EndDateUtc, DateTimeKind.Utc),
            IsActive = request.IsActive
        };
        var audit = new AuditRecord
        {
            Id = Guid.NewGuid(),
            ActorUserId = actor.UserId,
            ActorType = actor.ActorType,
            Action = "PromotionCreated",
            EntityType = "Promotion",
            EntityId = promotion.Id.ToString(),
            NewValueJson = JsonSerializer.Serialize(promotion),
            Reason = request.Reason.Trim(),
            OccurredAtUtc = DateTime.UtcNow
        };

        var created = await store.CreatePromotionAsync(promotion, audit, ct);
        return OperationResult<Promotion>.Ok(created, 201);
    }

    public async Task<OperationResult<SystemConfigurationItem>> UpdateSystemConfigAsync(
        string configKey,
        UpdateSystemConfigRequest request,
        RequestActor actor,
        CancellationToken ct = default)
    {
        var auth = await AuthorizationHelper.RequireRoleAsync(actor, auditService, "UpdateSystemConfig", "SystemConfiguration", configKey, ct, "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<SystemConfigurationItem>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }
        if (string.IsNullOrWhiteSpace(request.ConfigValue) || string.IsNullOrWhiteSpace(request.Reason))
        {
            return OperationResult<SystemConfigurationItem>.Fail("ValidationError", "ConfigValue and Reason are required.", 400);
        }

        var existing = await store.GetSystemConfigAsync(configKey, ct);
        if (existing is null)
        {
            return OperationResult<SystemConfigurationItem>.Fail("ConfigNotFound", $"Configuration key '{configKey}' not found.", 404);
        }

        var now = DateTime.UtcNow;
        var audit = new AuditRecord
        {
            Id = Guid.NewGuid(),
            ActorUserId = actor.UserId,
            ActorType = actor.ActorType,
            Action = "SystemConfigurationUpdated",
            EntityType = "SystemConfiguration",
            EntityId = configKey,
            OldValueJson = JsonSerializer.Serialize(new { existing.ConfigValue, existing.Version }),
            NewValueJson = JsonSerializer.Serialize(new { ConfigValue = request.ConfigValue.Trim(), Version = request.ExpectedVersion + 1 }),
            Reason = request.Reason.Trim(),
            OccurredAtUtc = now
        };

        return await store.UpdateSystemConfigAsync(configKey, request.ConfigValue.Trim(), request.ExpectedVersion, audit, now, ct);
    }

    private static string? ValidateServiceFields(
        string name,
        string serviceType,
        string requiredFieldsSchema,
        decimal minAmount,
        decimal maxAmount,
        string reason)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(serviceType) || string.IsNullOrWhiteSpace(reason))
        {
            return "Name, ServiceType, and Reason are required.";
        }
        if (minAmount <= 0 || maxAmount < minAmount)
        {
            return "MinAmount must be positive and less than or equal to MaxAmount.";
        }
        if (string.IsNullOrWhiteSpace(requiredFieldsSchema))
        {
            return "RequiredFieldsSchema JSON is required.";
        }
        try
        {
            using var _ = JsonDocument.Parse(requiredFieldsSchema);
        }
        catch (JsonException)
        {
            return "RequiredFieldsSchema must be valid JSON.";
        }
        return null;
    }
}
