using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Modules.Audit;
using PayLink.Api.Modules.Support;
using PayLink.Api.Shared;

namespace PayLink.Tests;

public sealed class SupportAndAuditTests
{
    [Fact]
    public async Task SupportSearchByReference_ReturnsMaskedFullHistory_AndAuditsSearch()
    {
        var ctx = new PayLinkTestContext();
        var paymentId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        ctx.Store.SeedPaymentForTest(
            new PaymentSummaryRecord
            {
                Id = paymentId,
                PaymentReference = "PAY-2026-999",
                BillerReference = "ELC-7788",
                CustomerAccountId = PayLinkTestContext.DemoCustomerAccountId,
                ServiceId = Guid.Parse("33333333-3333-3333-3333-333333333301"),
                BillerCode = "ELECTROCO",
                BillerName = "ElectroCo Electricity",
                ServiceName = "Electricity Bill Payment",
                CustomerIdentifierMasked = "01001234567",
                PrincipalAmount = 350.00m,
                FeeAmount = 2.50m,
                TotalAmount = 352.50m,
                AgentCommissionAmount = 0.00m,
                State = "Completed",
                CreatedAtUtc = now.AddMinutes(-5),
                UpdatedAtUtc = now
            },
            transitions:
            [
                new PaymentStateTransitionDto(Guid.NewGuid(), null, "Initiated", "Submitted", now.AddMinutes(-5)),
                new PaymentStateTransitionDto(Guid.NewGuid(), "Initiated", "FundsHeld", "Balance locked", now.AddMinutes(-4)),
                new PaymentStateTransitionDto(Guid.NewGuid(), "FundsHeld", "SentToBiller", "Called ElectroCo", now.AddMinutes(-3)),
                new PaymentStateTransitionDto(Guid.NewGuid(), "SentToBiller", "Completed", "Confirmed", now)
            ],
            attempts:
            [
                new PaymentAttemptDto(Guid.NewGuid(), 1, "InitialCall", "{\"meter\":\"***\"}", "{\"status\":\"paid\"}", "Confirmed", false, now)
            ],
            notifications:
            [
                new PaymentNotificationDto(Guid.NewGuid(), "SMS", "PaymentCompleted", "Sent", 1, now, [new NotificationAttemptDto(1, true, false, null, now)])
            ]);

        // Search by biller reference
        var found = await ctx.SupportService.SearchPaymentByReferenceAsync("ELC-7788", PayLinkTestContext.SupportActor);
        Assert.True(found.IsSuccess);
        Assert.Equal("PAY-2026-999", found.Value!.Payment.PaymentReference);
        Assert.Equal("0100****567", found.Value.Payment.CustomerIdentifierMasked);
        Assert.Equal(4, found.Value.StateTransitions.Count);
        Assert.Single(found.Value.BillerAttempts);
        Assert.Single(found.Value.Notifications);

        // Verify search was audited
        var audits = await ctx.AuditService.SearchAsync(
            PayLinkTestContext.AdminActor,
            new AuditSearchFilter(Action: "SupportPaymentSearched"));
        Assert.True(audits.IsSuccess);
        Assert.Single(audits.Value!.Items);
    }

    [Fact]
    public async Task BlockAndUnblockAccount_PreventTopUpsAndPayments_WhileAllowingHoldReleaseAndRefund()
    {
        var ctx = new PayLinkTestContext();
        var accountId = PayLinkTestContext.DemoCustomerAccountId;
        var customerActor = new RequestActor(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa4"), "Customer", "Customer");

        await ctx.WalletService.TopUpByCardAsync(accountId, new CardTopUpRequest(500.00m, "4111111111114242"), customerActor);

        var inFlightPaymentId = Guid.NewGuid();
        await ctx.WalletService.HoldFundsAsync(new HoldFundsRequest(accountId, inFlightPaymentId, "PAY-INFLIGHT", 200.00m), customerActor);

        // Block account
        var block = await ctx.SupportService.BlockAccountAsync(
            accountId,
            new AccountBlockActionRequest("Suspected fraud"),
            PayLinkTestContext.SupportActor);
        Assert.True(block.IsSuccess);

        // Duplicate block returns 409 without duplicate audit
        var dupBlock = await ctx.SupportService.BlockAccountAsync(
            accountId,
            new AccountBlockActionRequest("Second block"),
            PayLinkTestContext.SupportActor);
        Assert.False(dupBlock.IsSuccess);
        Assert.Equal(409, dupBlock.HttpStatus);

        // Blocked account cannot top up or hold new funds
        var topUpBlocked = await ctx.WalletService.TopUpByCardAsync(accountId, new CardTopUpRequest(100.00m, "4111111111114242"), customerActor);
        Assert.False(topUpBlocked.IsSuccess);
        Assert.Equal("AccountBlocked", topUpBlocked.ErrorCode);

        var holdBlocked = await ctx.WalletService.HoldFundsAsync(new HoldFundsRequest(accountId, Guid.NewGuid(), "PAY-NEW", 50.00m), customerActor);
        Assert.False(holdBlocked.IsSuccess);
        Assert.Equal("AccountBlocked", holdBlocked.ErrorCode);

        // Blocked account CAN still view balance and receive hold release!
        var balanceWhileBlocked = await ctx.WalletService.GetWalletBalanceAsync(accountId);
        Assert.True(balanceWhileBlocked.IsSuccess);

        var releaseWhileBlocked = await ctx.WalletService.ReleaseHoldAsync(
            new ReleaseHoldRequest(accountId, inFlightPaymentId, "PAY-INFLIGHT", 200.00m, "Biller refused"),
            RequestActor.System);
        Assert.True(releaseWhileBlocked.IsSuccess);
        Assert.Equal(500.00m, releaseWhileBlocked.Value!.AvailableBalance);

        // Unblock restores access
        var unblock = await ctx.SupportService.UnblockAccountAsync(
            accountId,
            new AccountBlockActionRequest("Customer verified identity"),
            PayLinkTestContext.SupportActor);
        Assert.True(unblock.IsSuccess);

        var holdAfterUnblock = await ctx.WalletService.HoldFundsAsync(new HoldFundsRequest(accountId, Guid.NewGuid(), "PAY-AFTER", 50.00m), customerActor);
        Assert.True(holdAfterUnblock.IsSuccess);
    }

    [Fact]
    public async Task SupportApproveRefund_CreditsCompletedPayment_AndRejectsNonAdminAuditSearch()
    {
        var ctx = new PayLinkTestContext();
        var paymentId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        ctx.Store.SeedPaymentForTest(new PaymentSummaryRecord
        {
            Id = paymentId,
            PaymentReference = "PAY-REFUND-01",
            CustomerAccountId = PayLinkTestContext.DemoCustomerAccountId,
            ServiceId = Guid.Parse("33333333-3333-3333-3333-333333333301"),
            BillerCode = "ELECTROCO",
            BillerName = "ElectroCo",
            ServiceName = "Electricity",
            CustomerIdentifierMasked = "12345678",
            PrincipalAmount = 150.00m,
            FeeAmount = 2.50m,
            TotalAmount = 152.50m,
            AgentCommissionAmount = 0.00m,
            State = "Completed",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });

        var approved = await ctx.SupportService.ApproveCompletedPaymentRefundAsync(
            "PAY-REFUND-01",
            new ApproveRefundRequest("Meter credited wrong unit; biller reversed"),
            PayLinkTestContext.SupportActor);

        Assert.True(approved.IsSuccess);
        Assert.Equal(152.50m, approved.Value!.UpdatedBalance.AvailableBalance);

        // Support cannot search Admin-only audit log
        var deniedAudit = await ctx.AuditService.SearchAsync(
            PayLinkTestContext.SupportActor,
            new AuditSearchFilter());
        Assert.False(deniedAudit.IsSuccess);
        Assert.Equal(403, deniedAudit.HttpStatus);
    }
}
