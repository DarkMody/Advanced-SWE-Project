using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Modules.Audit;
using PayLink.Api.Modules.BillerCatalog;
using PayLink.Api.Modules.Support;
using PayLink.Api.Persistence;
using PayLink.Api.Shared;

namespace PayLink.Tests;

internal sealed class PayLinkTestContext
{
    public InMemoryPayLinkStore Store { get; } = new();
    public AuditService AuditService { get; }
    public AccountsAndWalletService WalletService { get; }
    public BillerCatalogService CatalogService { get; }
    public SupportService SupportService { get; }

    public static readonly RequestActor AdminActor = new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1"), "Admin", "Admin");
    public static readonly RequestActor SupportActor = new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa2"), "Support", "Support");
    public static readonly RequestActor AgentActor = new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa3"), "Agent", "Agent");
    public static readonly Guid DemoAgentUserId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa3");
    public static readonly Guid DemoAgentAccountId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb3");
    public static readonly Guid DemoCustomerAccountId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb4");

    public PayLinkTestContext()
    {
        AuditService = new AuditService(Store);
        WalletService = new AccountsAndWalletService(Store, AuditService);
        CatalogService = new BillerCatalogService(Store, AuditService);
        SupportService = new SupportService(Store, AuditService);
    }

    public void AssertLedgerAuditInvariant()
    {
        var ledger = Store.GetAllLedgerEntriesSnapshot();
        var audits = Store.GetAllAuditRecordsSnapshot();

        var auditedLedgerIds = audits
            .Where(a => a.LedgerEntryId.HasValue)
            .Select(a => a.LedgerEntryId!.Value)
            .ToList();

        Assert.Equal(ledger.Count, auditedLedgerIds.Distinct().Count());
        foreach (var entry in ledger)
        {
            Assert.Contains(entry.Id, auditedLedgerIds);
        }
    }
}
