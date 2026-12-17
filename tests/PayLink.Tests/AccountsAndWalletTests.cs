using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Shared;

namespace PayLink.Tests;

public sealed class AccountsAndWalletTests
{
    [Fact]
    public async Task RegisterCustomer_CreatesBasicAccountAndEmptyWallet_AndRejectsDuplicates()
    {
        var ctx = new PayLinkTestContext();

        var created = await ctx.WalletService.RegisterCustomerAsync(
            new RegisterCustomerRequest("Mona Ali", "01012345678", "Secret123"));

        Assert.True(created.IsSuccess);
        Assert.Equal(201, created.HttpStatus);
        Assert.Equal(VerificationLevel.Basic, created.Value!.VerificationLevel);
        Assert.Equal(5000.00m, created.Value.DailyLimitAmount);
        Assert.Equal(0.00m, created.Value.Wallet.AvailableBalance);
        Assert.Equal(0.00m, created.Value.Wallet.HeldBalance);
        Assert.Contains("****", created.Value.MaskedPhoneNumber);

        var duplicate = await ctx.WalletService.RegisterCustomerAsync(
            new RegisterCustomerRequest("Mona Duplicate", "01012345678", "Secret123"));

        Assert.False(duplicate.IsSuccess);
        Assert.Equal(409, duplicate.HttpStatus);
        Assert.Equal("PhoneAlreadyRegistered", duplicate.ErrorCode);

        var profile = await ctx.WalletService.GetProfileAsync(created.Value.AccountId);
        Assert.True(profile.IsSuccess);
        Assert.Equal("Mona Ali", profile.Value!.FullName);

        var forbiddenHistory = await ctx.WalletService.GetTransactionHistoryAsync(
            created.Value.AccountId,
            new RequestActor(Guid.NewGuid(), "Customer", "Customer"));
        Assert.False(forbiddenHistory.IsSuccess);
        Assert.Equal(403, forbiddenHistory.HttpStatus);
    }

    [Fact]
    public async Task UpgradeToVerified_RaisesDailyLimit_AndIsIdempotent()
    {
        var ctx = new PayLinkTestContext();
        var reg = await ctx.WalletService.RegisterCustomerAsync(
            new RegisterCustomerRequest("Karim Hassan", "01098765432", "Pass1234"));
        var accountId = reg.Value!.AccountId;

        // Non-staff user is denied and audited
        var denied = await ctx.WalletService.UpgradeToVerifiedAsync(
            accountId,
            new UpgradeVerificationRequest("Self upgrade attempt"),
            new RequestActor(reg.Value.UserId, "Customer", "Customer"));
        Assert.False(denied.IsSuccess);
        Assert.Equal(403, denied.HttpStatus);

        // Staff upgrade succeeds
        var first = await ctx.WalletService.UpgradeToVerifiedAsync(
            accountId,
            new UpgradeVerificationRequest("National ID verified"),
            PayLinkTestContext.SupportActor);
        Assert.True(first.IsSuccess);
        Assert.False(first.Value!.AlreadyVerified);
        Assert.Equal(VerificationLevel.Verified, first.Value.VerificationLevel);
        Assert.Equal(30000.00m, first.Value.DailyLimitAmount);

        // Second upgrade is safe no-op
        var second = await ctx.WalletService.UpgradeToVerifiedAsync(
            accountId,
            new UpgradeVerificationRequest("Duplicate KYC"),
            PayLinkTestContext.SupportActor);
        Assert.True(second.IsSuccess);
        Assert.True(second.Value!.AlreadyVerified);
    }

    [Fact]
    public async Task TopUpCardAndAgentCash_UpdateLedgerAndEnforceValidation()
    {
        var ctx = new PayLinkTestContext();
        var accountId = PayLinkTestContext.DemoCustomerAccountId;
        var customerActor = new RequestActor(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa4"), "Customer", "Customer");

        var declined = await ctx.WalletService.TopUpByCardAsync(
            accountId,
            new CardTopUpRequest(200.00m, "4111111111110000"),
            customerActor);
        Assert.False(declined.IsSuccess);
        Assert.Equal("CardDeclined", declined.ErrorCode);

        var cardOk = await ctx.WalletService.TopUpByCardAsync(
            accountId,
            new CardTopUpRequest(500.00m, "4111111111111234"),
            customerActor);
        Assert.True(cardOk.IsSuccess);
        Assert.Equal(500.00m, cardOk.Value!.UpdatedBalance.AvailableBalance);

        var cashOk = await ctx.WalletService.TopUpByAgentCashAsync(
            accountId,
            new AgentCashTopUpRequest(PayLinkTestContext.DemoAgentUserId, 250.50m, "Cash deposit"),
            PayLinkTestContext.AgentActor);
        Assert.True(cashOk.IsSuccess);
        Assert.Equal(750.50m, cashOk.Value!.UpdatedBalance.AvailableBalance);

        var history = await ctx.WalletService.GetTransactionHistoryAsync(accountId, customerActor, 1, 10);
        Assert.True(history.IsSuccess);
        Assert.Equal(2, history.Value!.TotalCount);
        Assert.Equal(LedgerEntryType.TopUpAgentCash, history.Value.Items[0].EntryType);
        Assert.Equal(PayLinkTestContext.DemoAgentUserId, history.Value.Items[0].InitiatingAgentUserId);

        ctx.AssertLedgerAuditInvariant();
    }

    [Fact]
    public async Task HoldFinalizeAndRelease_MaintainExactBalancesAndAgentCommission()
    {
        var ctx = new PayLinkTestContext();
        var customerId = PayLinkTestContext.DemoCustomerAccountId;
        var customerActor = new RequestActor(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa4"), "Customer", "Customer");

        await ctx.WalletService.TopUpByCardAsync(customerId, new CardTopUpRequest(1000.00m, "4111111111114242"), customerActor);

        var payment1 = Guid.NewGuid();
        var hold1 = await ctx.WalletService.HoldFundsAsync(
            new HoldFundsRequest(customerId, payment1, "PAY-001", 352.50m),
            PayLinkTestContext.AgentActor);
        Assert.True(hold1.IsSuccess);
        Assert.Equal(647.50m, hold1.Value!.AvailableBalance);
        Assert.Equal(352.50m, hold1.Value.HeldBalance);

        // Finalize payment 1 with 40% of 2.50 EGP fee = 1.00 EGP commission to agent
        var finalize = await ctx.WalletService.FinalizeHoldAsync(
            new FinalizeHoldRequest(customerId, PayLinkTestContext.DemoAgentUserId, payment1, "PAY-001", 350.00m, 2.50m, 1.00m),
            RequestActor.System);
        Assert.True(finalize.IsSuccess);
        Assert.Equal(647.50m, finalize.Value!.AvailableBalance);
        Assert.Equal(0.00m, finalize.Value.HeldBalance);

        var agentWallet = await ctx.WalletService.GetWalletBalanceAsync(PayLinkTestContext.DemoAgentAccountId);
        Assert.Equal(1.00m, agentWallet.Value!.AvailableBalance);

        // Hold & release payment 2
        var payment2 = Guid.NewGuid();
        await ctx.WalletService.HoldFundsAsync(
            new HoldFundsRequest(customerId, payment2, "PAY-002", 102.50m),
            customerActor);
        var release = await ctx.WalletService.ReleaseHoldAsync(
            new ReleaseHoldRequest(customerId, payment2, "PAY-002", 102.50m, "AquaCo refused"),
            RequestActor.System);
        Assert.True(release.IsSuccess);
        Assert.Equal(647.50m, release.Value!.AvailableBalance);
        Assert.Equal(0.00m, release.Value.HeldBalance);

        ctx.AssertLedgerAuditInvariant();
    }
}
