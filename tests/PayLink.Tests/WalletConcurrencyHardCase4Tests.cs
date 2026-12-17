using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Shared;

namespace PayLink.Tests;

/// <summary>
/// Hard Case #4: Two or more payments from the same wallet arrive at the exact same moment
/// and the balance covers only one. Exactly one must succeed, others are rejected,
/// and the wallet available balance must never go negative.
/// </summary>
public sealed class WalletConcurrencyHardCase4Tests
{
    [Fact]
    public async Task ParallelHolds_WhenBalanceCoversOnlyOne_AllowExactlyOneAndNeverGoNegative()
    {
        var ctx = new PayLinkTestContext();
        var accountId = PayLinkTestContext.DemoCustomerAccountId;
        var customerActor = new RequestActor(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa4"), "Customer", "Customer");

        // Balance = 400.00 EGP; each payment needs 352.50 EGP (covers only ONE payment)
        var topUp = await ctx.WalletService.TopUpByCardAsync(
            accountId,
            new CardTopUpRequest(400.00m, "4111111111114242"),
            customerActor);
        Assert.True(topUp.IsSuccess);

        const int parallelRequests = 50;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(1, parallelRequests).Select(async i =>
        {
            await gate.Task;
            return await ctx.WalletService.HoldFundsAsync(
                new HoldFundsRequest(accountId, Guid.NewGuid(), $"PAY-CONC-{i:D3}", 352.50m),
                customerActor);
        }).ToArray();

        gate.SetResult();
        var results = await Task.WhenAll(tasks);

        var succeeded = results.Count(r => r.IsSuccess);
        var rejected = results.Count(r => !r.IsSuccess && r.ErrorCode == "InsufficientFunds");

        Assert.Equal(1, succeeded);
        Assert.Equal(parallelRequests - 1, rejected);

        var finalBalance = (await ctx.WalletService.GetWalletBalanceAsync(accountId)).Value!;
        Assert.True(finalBalance.AvailableBalance >= 0.00m);
        Assert.Equal(47.50m, finalBalance.AvailableBalance);
        Assert.Equal(352.50m, finalBalance.HeldBalance);

        ctx.AssertLedgerAuditInvariant();
    }

    [Fact]
    public async Task ParallelHoldsAndConcurrentBlock_NeverLeaveHalfProcessedState()
    {
        var ctx = new PayLinkTestContext();
        var accountId = PayLinkTestContext.DemoCustomerAccountId;
        var customerActor = new RequestActor(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa4"), "Customer", "Customer");

        await ctx.WalletService.TopUpByCardAsync(
            accountId,
            new CardTopUpRequest(2000.00m, "4111111111114242"),
            customerActor);

        var holdTasks = Enumerable.Range(1, 20).Select(i => Task.Run(() =>
            ctx.WalletService.HoldFundsAsync(
                new HoldFundsRequest(accountId, Guid.NewGuid(), $"PAY-RACE-{i:D2}", 250.00m),
                customerActor)));

        var blockTask = Task.Run(() =>
            ctx.SupportService.BlockAccountAsync(
                accountId,
                new Api.Modules.Support.AccountBlockActionRequest("Suspicious velocity"),
                PayLinkTestContext.SupportActor));

        var holdResults = await Task.WhenAll(holdTasks);
        var blockResult = await blockTask;

        Assert.True(blockResult.IsSuccess);

        var finalBalance = (await ctx.WalletService.GetWalletBalanceAsync(accountId)).Value!;
        var successCount = holdResults.Count(r => r.IsSuccess);
        Assert.Equal(2000.00m - (successCount * 250.00m), finalBalance.AvailableBalance);
        Assert.Equal(successCount * 250.00m, finalBalance.HeldBalance);
        Assert.True(finalBalance.AvailableBalance >= 0.00m);
        ctx.AssertLedgerAuditInvariant();
    }
}
