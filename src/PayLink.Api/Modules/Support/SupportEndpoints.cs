using PayLink.Api.Endpoints;
using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Persistence;

namespace PayLink.Api.Modules.Support;

public static class SupportEndpoints
{
    public static void MapSupportEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/support").WithTags("Support Operations");

        group.MapGet("/payments/{reference}", async (
            string reference,
            HttpContext http,
            IPayLinkStore store,
            ISupportService service,
            CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.SearchPaymentByReferenceAsync(reference, actor, ct));
        })
        .WithSummary("Search a payment by PayLink reference or biller reference and view full history (Support/Admin)")
        .Produces<PaymentSearchResponse>(200)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(404);

        group.MapPost("/accounts/{accountId:guid}/block", async (
            Guid accountId,
            AccountBlockActionRequest request,
            HttpContext http,
            IPayLinkStore store,
            ISupportService service,
            CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.BlockAccountAsync(accountId, request, actor, ct));
        })
        .WithSummary("Manually block a customer or agent account with a mandatory reason (Support/Admin)")
        .Produces<AccountBlockActionResponse>(200)
        .Produces<ApiErrorResponse>(400)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(404)
        .Produces<ApiErrorResponse>(409);

        group.MapPost("/accounts/{accountId:guid}/unblock", async (
            Guid accountId,
            AccountBlockActionRequest request,
            HttpContext http,
            IPayLinkStore store,
            ISupportService service,
            CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.UnblockAccountAsync(accountId, request, actor, ct));
        })
        .WithSummary("Unblock an account and clear any automatic velocity blocks (Support/Admin)")
        .Produces<AccountBlockActionResponse>(200)
        .Produces<ApiErrorResponse>(400)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(404)
        .Produces<ApiErrorResponse>(409);

        group.MapGet("/accounts/{accountId:guid}/blocks", async (
            Guid accountId,
            HttpContext http,
            IPayLinkStore store,
            ISupportService service,
            CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.GetAccountBlocksAsync(accountId, actor, ct));
        })
        .WithSummary("View block history for an account (Support/Admin)")
        .Produces<IReadOnlyList<AccountBlock>>(200)
        .Produces<ApiErrorResponse>(403);

        group.MapPost("/payments/{reference}/refund", async (
            string reference,
            ApproveRefundRequest request,
            HttpContext http,
            IPayLinkStore store,
            ISupportService service,
            CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.ApproveCompletedPaymentRefundAsync(reference, request, actor, ct));
        })
        .WithSummary("Approve and issue a refund for a Completed payment (Support/Admin)")
        .Produces<ApproveRefundResponse>(200)
        .Produces<ApiErrorResponse>(400)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(404)
        .Produces<ApiErrorResponse>(409);

        group.MapGet("/refund-requests", async (
            HttpContext http,
            IPayLinkStore store,
            ISupportService service,
            RefundRequestStatus? status = null,
            CancellationToken ct = default) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.GetRefundRequestsAsync(status, actor, ct));
        })
        .WithSummary("List customer-submitted refund requests (Support/Admin)")
        .Produces<IReadOnlyList<RefundRequestRecord>>(200)
        .Produces<ApiErrorResponse>(403);

        app.MapPost("/api/v1/payments/{reference}/refund-request", async (
            string reference,
            CustomerRefundRequestInput request,
            HttpContext http,
            IPayLinkStore store,
            ISupportService service,
            CancellationToken ct) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            return EndpointHelpers.ToHttpResult(await service.RequestCustomerRefundAsync(reference, request, actor, ct));
        })
        .WithTags("Customer Refunds")
        .WithSummary("Submit a refund request for a Completed payment (Customer)")
        .Produces<RefundRequestRecord>(201)
        .Produces<ApiErrorResponse>(400)
        .Produces<ApiErrorResponse>(403)
        .Produces<ApiErrorResponse>(404)
        .Produces<ApiErrorResponse>(409);
    }
}
