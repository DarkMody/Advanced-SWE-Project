using PayLink.Api.Endpoints;
using PayLink.Api.Modules.Audit;
using PayLink.Api.Persistence;

namespace PayLink.Api.Modules.AccountsAndWallet;

public static class AccountsAndWalletEndpoints
{
    public static void MapAccountsAndWalletEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/accounts").WithTags("Accounts & Wallet");

        group.MapPost("/register", async (
            RegisterCustomerRequest request,
            IAccountsAndWalletService service,
            CancellationToken ct) =>
        {
            var result = await service.RegisterCustomerAsync(request, ct);
            return EndpointHelpers.ToHttpResult(result);
        })
        .WithSummary("Register a new customer with Basic verification level and an empty EGP wallet")
        .Produces<AccountProfileResponse>(201)
        .Produces<ApiErrorResponse>(400)
        .Produces<ApiErrorResponse>(409);

        group.MapGet("/{accountId:guid}", async (
            Guid accountId,
            HttpContext http,
            IPayLinkStore store,
            IAuditService auditService,
            IAccountsAndWalletService service,
            CancellationToken ct) =>
        {
            var denied = await EndpointHelpers.EnsureAccountReadAccessAsync(http, store, auditService, accountId);
            if (denied is not null) return denied;
            var result = await service.GetProfileAsync(accountId, ct);
            return EndpointHelpers.ToHttpResult(result);
        })
        .WithSummary("Get customer/agent account profile, verification limits, and wallet balance")
        .Produces<AccountProfileResponse>(200)
        .Produces<ApiErrorResponse>(401)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(404);

        group.MapPost("/{accountId:guid}/verify", async (
            Guid accountId,
            UpgradeVerificationRequest request,
            HttpContext http,
            IPayLinkStore store,
            IAccountsAndWalletService service,
            CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            var result = await service.UpgradeToVerifiedAsync(accountId, request, actor, ct);
            return EndpointHelpers.ToHttpResult(result);
        })
        .WithSummary("Upgrade a Basic account to Verified (Admin/Support)")
        .Produces<UpgradeVerificationResponse>(200)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(404);

        group.MapGet("/{accountId:guid}/wallet", async (
            Guid accountId,
            HttpContext http,
            IPayLinkStore store,
            IAuditService auditService,
            IAccountsAndWalletService service,
            CancellationToken ct) =>
        {
            var denied = await EndpointHelpers.EnsureAccountReadAccessAsync(http, store, auditService, accountId);
            if (denied is not null) return denied;
            var result = await service.GetWalletBalanceAsync(accountId, ct);
            return EndpointHelpers.ToHttpResult(result);
        })
        .WithSummary("Get available and held wallet balances computed strictly from ledger entries")
        .Produces<WalletBalance>(200)
        .Produces<ApiErrorResponse>(401)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(404);

        group.MapGet("/{accountId:guid}/wallet/transactions", async (
            Guid accountId,
            HttpContext http,
            IPayLinkStore store,
            IAccountsAndWalletService service,
            int page = 1,
            int pageSize = 20,
            CancellationToken ct = default) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            var result = await service.GetTransactionHistoryAsync(accountId, actor, page, pageSize, ct);
            return EndpointHelpers.ToHttpResult(result);
        })
        .WithSummary("Get paged wallet ledger transaction history (newest first)")
        .Produces<PagedResult<LedgerEntry>>(200)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(404);

        group.MapPost("/{accountId:guid}/wallet/topups/card", async (
            Guid accountId,
            CardTopUpRequest request,
            HttpContext http,
            IPayLinkStore store,
            IAccountsAndWalletService service,
            CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            var result = await service.TopUpByCardAsync(accountId, request, actor, ct);
            return EndpointHelpers.ToHttpResult(result);
        })
        .WithSummary("Top up wallet using a simulated card")
        .Produces<TopUpResponse>(200)
        .Produces<ApiErrorResponse>(400)
        .Produces<ApiErrorResponse>(422);

        group.MapPost("/{accountId:guid}/wallet/topups/agent-cash", async (
            Guid accountId,
            AgentCashTopUpRequest request,
            HttpContext http,
            IPayLinkStore store,
            IAccountsAndWalletService service,
            CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            var result = await service.TopUpByAgentCashAsync(accountId, request, actor, ct);
            return EndpointHelpers.ToHttpResult(result);
        })
        .WithSummary("Top up a customer wallet with cash via an active Agent")
        .Produces<TopUpResponse>(200)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(404)
        .Produces<ApiErrorResponse>(422);
    }
}
