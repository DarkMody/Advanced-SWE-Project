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

    [Fact]
    public async Task CustomerRefundRequest_EnforcesOwnershipAndState_AndMarksApprovedWhenSupportRefunds()
    {
        var ctx = new PayLinkTestContext();
        var customerActor = new RequestActor(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa4"), "Customer", "Customer");
        var otherCustomerActor = new RequestActor(Guid.NewGuid(), "Customer", "Customer");
        var paymentId = Guid.NewGuid();
        var failedPaymentId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        ctx.Store.SeedPaymentForTest(new PaymentSummaryRecord
        {
            Id = paymentId,
            PaymentReference = "PAY-CUST-REFUND-01",
            CustomerAccountId = PayLinkTestContext.DemoCustomerAccountId,
            ServiceId = Guid.Parse("33333333-3333-3333-3333-333333333301"),
            BillerCode = "ELECTROCO",
            BillerName = "ElectroCo Electricity",
            ServiceName = "Electricity Bill Payment",
            CustomerIdentifierMasked = "12345678",
            PrincipalAmount = 200.00m,
            FeeAmount = 2.50m,
            TotalAmount = 202.50m,
            AgentCommissionAmount = 0.00m,
            State = "Completed",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });

        ctx.Store.SeedPaymentForTest(new PaymentSummaryRecord
        {
            Id = failedPaymentId,
            PaymentReference = "PAY-FAILED-01",
            CustomerAccountId = PayLinkTestContext.DemoCustomerAccountId,
            ServiceId = Guid.Parse("33333333-3333-3333-3333-333333333301"),
            BillerCode = "ELECTROCO",
            BillerName = "ElectroCo Electricity",
            ServiceName = "Electricity Bill Payment",
            CustomerIdentifierMasked = "12345678",
            PrincipalAmount = 100.00m,
            FeeAmount = 2.50m,
            TotalAmount = 102.50m,
            AgentCommissionAmount = 0.00m,
            State = "Failed",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        });

        // Another customer cannot request a refund for Sara's payment
        var wrongOwner = await ctx.SupportService.RequestCustomerRefundAsync(
            "PAY-CUST-REFUND-01",
            new CustomerRefundRequestInput("Not my payment"),
            otherCustomerActor);
        Assert.False(wrongOwner.IsSuccess);
        Assert.Equal(403, wrongOwner.HttpStatus);

        // Failed payment cannot be requested for completed-payment refund
        var wrongState = await ctx.SupportService.RequestCustomerRefundAsync(
            "PAY-FAILED-01",
            new CustomerRefundRequestInput("Want refund"),
            customerActor);
        Assert.False(wrongState.IsSuccess);
        Assert.Equal(409, wrongState.HttpStatus);

        // Valid customer request succeeds with 201 Pending
        var created = await ctx.SupportService.RequestCustomerRefundAsync(
            "PAY-CUST-REFUND-01",
            new CustomerRefundRequestInput("Double-charged by meter terminal"),
            customerActor);
        Assert.True(created.IsSuccess);
        Assert.Equal(201, created.HttpStatus);
        Assert.Equal(RefundRequestStatus.Pending, created.Value!.Status);

        // Duplicate pending request is rejected with 409
        var duplicate = await ctx.SupportService.RequestCustomerRefundAsync(
            "PAY-CUST-REFUND-01",
            new CustomerRefundRequestInput("Retry request"),
            customerActor);
        Assert.False(duplicate.IsSuccess);
        Assert.Equal(409, duplicate.HttpStatus);

        // Support lists pending requests
        var pendingList = await ctx.SupportService.GetRefundRequestsAsync(RefundRequestStatus.Pending, PayLinkTestContext.SupportActor);
        Assert.True(pendingList.IsSuccess);
        Assert.Single(pendingList.Value!);

        // Support approves the refund -> balance credited and request marked Approved
        var approved = await ctx.SupportService.ApproveCompletedPaymentRefundAsync(
            "PAY-CUST-REFUND-01",
            new ApproveRefundRequest("Verified with ElectroCo"),
            PayLinkTestContext.SupportActor);
        Assert.True(approved.IsSuccess);
        Assert.Equal(202.50m, approved.Value!.UpdatedBalance.AvailableBalance);

        var approvedList = await ctx.SupportService.GetRefundRequestsAsync(RefundRequestStatus.Approved, PayLinkTestContext.SupportActor);
        Assert.True(approvedList.IsSuccess);
        Assert.Single(approvedList.Value!);
        Assert.Equal("Verified with ElectroCo", approvedList.Value![0].ResolutionNote);
    }

    [Fact]
    public async Task DailyTotalsReport_AggregatesPaymentsByBillerForCairoDay_AndAuditsUnauthorizedAccess()
    {
        var ctx = new PayLinkTestContext();
        var cairoDate = new DateOnly(2026, 12, 17);
        var insideDayUtc = new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);
        var previousDayUtc = new DateTime(2026, 12, 16, 20, 0, 0, DateTimeKind.Utc);

        ctx.Store.SeedPaymentForTest(new PaymentSummaryRecord
        {
            Id = Guid.NewGuid(),
            PaymentReference = "PAY-DAY-1",
            CustomerAccountId = PayLinkTestContext.DemoCustomerAccountId,
            InitiatingAgentAccountId = PayLinkTestContext.DemoAgentAccountId,
            ServiceId = Guid.Parse("33333333-3333-3333-3333-333333333301"),
            BillerCode = "ELECTROCO",
            BillerName = "ElectroCo Electricity",
            ServiceName = "Electricity Bill Payment",
            CustomerIdentifierMasked = "1234****56",
            PrincipalAmount = 350.00m,
            FeeAmount = 2.50m,
            TotalAmount = 352.50m,
            AgentCommissionAmount = 1.00m,
            State = "Completed",
            CreatedAtUtc = insideDayUtc,
            UpdatedAtUtc = insideDayUtc
        });

        ctx.Store.SeedPaymentForTest(new PaymentSummaryRecord
        {
            Id = Guid.NewGuid(),
            PaymentReference = "PAY-DAY-2",
            CustomerAccountId = PayLinkTestContext.DemoCustomerAccountId,
            ServiceId = Guid.Parse("33333333-3333-3333-3333-333333333302"),
            BillerCode = "AQUACO",
            BillerName = "AquaCo Water",
            ServiceName = "Water Bill Payment",
            CustomerIdentifierMasked = "SUB****12",
            PrincipalAmount = 120.00m,
            FeeAmount = 2.50m,
            TotalAmount = 122.50m,
            AgentCommissionAmount = 0.00m,
            State = "Failed",
            CreatedAtUtc = insideDayUtc.AddHours(1),
            UpdatedAtUtc = insideDayUtc.AddHours(1)
        });

        ctx.Store.SeedPaymentForTest(new PaymentSummaryRecord
        {
            Id = Guid.NewGuid(),
            PaymentReference = "PAY-YESTERDAY",
            CustomerAccountId = PayLinkTestContext.DemoCustomerAccountId,
            ServiceId = Guid.Parse("33333333-3333-3333-3333-333333333301"),
            BillerCode = "ELECTROCO",
            BillerName = "ElectroCo Electricity",
            ServiceName = "Electricity Bill Payment",
            CustomerIdentifierMasked = "1234****56",
            PrincipalAmount = 500.00m,
            FeeAmount = 2.50m,
            TotalAmount = 502.50m,
            AgentCommissionAmount = 0.00m,
            State = "Completed",
            CreatedAtUtc = previousDayUtc,
            UpdatedAtUtc = previousDayUtc
        });

        // Non-admin rejected and audited
        var denied = await ctx.AuditService.GetDailyTotalsAsync(PayLinkTestContext.SupportActor, cairoDate);
        Assert.False(denied.IsSuccess);
        Assert.Equal(403, denied.HttpStatus);

        var deniedAudits = await ctx.AuditService.SearchAsync(
            PayLinkTestContext.AdminActor,
            new AuditSearchFilter(Action: "AccessDenied"));
        Assert.True(deniedAudits.IsSuccess);
        Assert.Contains(deniedAudits.Value!.Items, a => a.EntityType == "DailyTotalsReport");

        // Admin receives exact Cairo day totals
        var report = await ctx.AuditService.GetDailyTotalsAsync(PayLinkTestContext.AdminActor, cairoDate);
        Assert.True(report.IsSuccess);
        Assert.Equal("2026-12-17", report.Value!.Date);
        Assert.Equal(2, report.Value.TotalPaymentCount);
        Assert.Equal(1, report.Value.CompletedPaymentCount);
        Assert.Equal(1, report.Value.FailedPaymentCount);
        Assert.Equal(350.00m, report.Value.TotalPaymentVolume);
        Assert.Equal(2.50m, report.Value.TotalFeeIncome);
        Assert.Equal(1.00m, report.Value.TotalAgentCommissionPaid);
        Assert.Equal(2, report.Value.ByBiller.Count);
    }
}
