using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PayLink.Api.Database;
using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Modules.Audit;
using PayLink.Api.Modules.BillerCatalog;
using PayLink.Api.Modules.Support;
using PayLink.Api.Persistence;
using PayLink.Api.Shared;

namespace PayLink.Tests;

[CollectionDefinition("PostgresIntegration", DisableParallelization = true)]
public sealed class PostgresIntegrationCollection : ICollectionFixture<PostgresTestFixture>
{
}

[Collection("PostgresIntegration")]
public sealed class PostgresIntegrationTests(PostgresTestFixture fixture)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static string UniquePhone() => $"015{Random.Shared.Next(10000000, 99999999)}";

    [SkippableFact]
    public async Task Migrations_CreateAll22TablesAndOptionalEmail_AreIdempotent_AndEnforceAppendOnlyTriggers()
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason);

        // Running migrations again must be completely idempotent
        var migrator = new DatabaseMigrator(fixture.ConnectionString, NullLogger<DatabaseMigrator>.Instance);
        await migrator.MigrateAsync();

        await using var conn = new NpgsqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();

        await using (var migCmd = new NpgsqlCommand("""SELECT COUNT(*) FROM "SchemaMigrations";""", conn))
        {
            var appliedCount = Convert.ToInt32(await migCmd.ExecuteScalarAsync());
            Assert.Equal(8, appliedCount);
        }

        var expectedTables = new[]
        {
            "Users", "Accounts", "Wallets", "AccountBlocks",
            "Billers", "Services", "FeeRules", "Promotions", "PaymentLimits", "SystemConfigurations",
            "Payments", "LedgerEntries", "AuditRecords", "PaymentStateTransitions",
            "PaymentSubmissionAttempts", "PaymentAttempts", "IdempotencyRecords",
            "Notifications", "NotificationAttempts", "RefundRequests", "ReconciliationReports", "SchemaMigrations"
        };

        var actualTables = new HashSet<string>(StringComparer.Ordinal);
        await using (var tblCmd = new NpgsqlCommand("""
            SELECT table_name
            FROM information_schema.tables
            WHERE table_schema = 'public' AND table_type = 'BASE TABLE';
            """, conn))
        await using (var reader = await tblCmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                actualTables.Add(reader.GetString(0));
            }
        }

        foreach (var table in expectedTables)
        {
            Assert.Contains(table, actualTables);
        }

        await using (var emailColumnCmd = new NpgsqlCommand("""SELECT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'Users' AND column_name = 'EmailAddress');""", conn))
        {
            Assert.True((bool)(await emailColumnCmd.ExecuteScalarAsync())!);
        }

        // Migration prefixes are a public sequence: duplicate or missing numbers make deployments ambiguous.
        var migrationDirectory = Path.Combine(AppContext.BaseDirectory, "Database", "Migrations");
        var migrationVersions = Directory.GetFiles(migrationDirectory, "*.sql")
            .Select(file => Path.GetFileName(file).Split('_', 2)[0])
            .Select(prefix => int.Parse(prefix, System.Globalization.CultureInfo.InvariantCulture))
            .Order()
            .ToArray();
        Assert.Equal(Enumerable.Range(1, 8), migrationVersions);

        // Create a real ledger entry + audit record and verify append-only triggers block UPDATE/DELETE
        var reg = await fixture.WalletService.RegisterCustomerAsync(
            new RegisterCustomerRequest("Trigger Check", UniquePhone(), "StrongPass1"));
        Assert.True(reg.IsSuccess);

        var customerActor = new RequestActor(reg.Value!.UserId, "Customer", "Customer");
        var topUp = await fixture.WalletService.TopUpByCardAsync(
            reg.Value.AccountId,
            new CardTopUpRequest(100.00m, "4111111111114242"),
            customerActor);
        Assert.True(topUp.IsSuccess);

        var ledgerId = topUp.Value!.LedgerEntryId;

        var updateLedgerEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var cmd = new NpgsqlCommand("""UPDATE "LedgerEntries" SET "AvailableDelta" = 9999 WHERE "Id" = @id;""", conn);
            cmd.Parameters.AddWithValue("id", ledgerId);
            await cmd.ExecuteNonQueryAsync();
        });
        Assert.Contains("append-only", updateLedgerEx.Message, StringComparison.OrdinalIgnoreCase);

        var deleteLedgerEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var cmd = new NpgsqlCommand("""DELETE FROM "LedgerEntries" WHERE "Id" = @id;""", conn);
            cmd.Parameters.AddWithValue("id", ledgerId);
            await cmd.ExecuteNonQueryAsync();
        });
        Assert.Contains("append-only", deleteLedgerEx.Message, StringComparison.OrdinalIgnoreCase);

        var updateAuditEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var cmd = new NpgsqlCommand("""UPDATE "AuditRecords" SET "Reason" = 'Tampered' WHERE "LedgerEntryId" = @id;""", conn);
            cmd.Parameters.AddWithValue("id", ledgerId);
            await cmd.ExecuteNonQueryAsync();
        });
        Assert.Contains("append-only", updateAuditEx.Message, StringComparison.OrdinalIgnoreCase);

        var deleteAuditEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var cmd = new NpgsqlCommand("""DELETE FROM "AuditRecords" WHERE "LedgerEntryId" = @id;""", conn);
            cmd.Parameters.AddWithValue("id", ledgerId);
            await cmd.ExecuteNonQueryAsync();
        });
        Assert.Contains("append-only", deleteAuditEx.Message, StringComparison.OrdinalIgnoreCase);
    }

    [SkippableFact]
    public async Task PostgresStore_CustomerWalletHoldFinalizeReleaseAndCatalog_PersistAcrossConnections()
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason);

        var phone = UniquePhone();
        var reg = await fixture.WalletService.RegisterCustomerAsync(
            new RegisterCustomerRequest("Postgres Persist User", phone, "SecretPass1"));
        Assert.True(reg.IsSuccess);
        var accountId = reg.Value!.AccountId;
        var customerActor = new RequestActor(reg.Value.UserId, "Customer", "Customer");

        // Duplicate phone rejected in PostgreSQL via UNIQUE constraint
        var dupReg = await fixture.WalletService.RegisterCustomerAsync(
            new RegisterCustomerRequest("Duplicate Phone", phone, "SecretPass1"));
        Assert.False(dupReg.IsSuccess);
        Assert.Equal(409, dupReg.HttpStatus);

        // Upgrade verification -> Verified (idempotent on 2nd call)
        var upg1 = await fixture.WalletService.UpgradeToVerifiedAsync(
            accountId,
            new UpgradeVerificationRequest("KYC verified"),
            PayLinkTestContext.SupportActor);
        Assert.True(upg1.IsSuccess);
        Assert.False(upg1.Value!.AlreadyVerified);
        Assert.Equal(VerificationLevel.Verified, upg1.Value.VerificationLevel);

        var upg2 = await fixture.WalletService.UpgradeToVerifiedAsync(
            accountId,
            new UpgradeVerificationRequest("KYC repeat"),
            PayLinkTestContext.SupportActor);
        Assert.True(upg2.IsSuccess);
        Assert.True(upg2.Value!.AlreadyVerified);

        // Top up by card and agent cash
        var card = await fixture.WalletService.TopUpByCardAsync(
            accountId,
            new CardTopUpRequest(500.00m, "4111111111114242"),
            customerActor);
        Assert.True(card.IsSuccess);

        var cash = await fixture.WalletService.TopUpByAgentCashAsync(
            accountId,
            new AgentCashTopUpRequest(PayLinkTestContext.DemoAgentUserId, 200.00m, "Cash desk"),
            PayLinkTestContext.AgentActor);
        Assert.True(cash.IsSuccess);

        // Seed Payments rows so LedgerEntries FK constraints are satisfied if referenced, or test Hold/Finalize/Release with real Payments
        var payment1 = Guid.NewGuid();
        var payment2 = Guid.NewGuid();
        await InsertPaymentRowAsync(payment1, $"PAY-PG-FIN-{Guid.NewGuid():N}"[..20], accountId, PayLinkTestContext.DemoAgentAccountId, 300.00m, 2.50m, 1.00m, "Completed", DateTime.UtcNow);
        await InsertPaymentRowAsync(payment2, $"PAY-PG-REL-{Guid.NewGuid():N}"[..20], accountId, null, 100.00m, 2.50m, 0.00m, "Failed", DateTime.UtcNow);

        var hold1 = await fixture.WalletService.HoldFundsAsync(
            new HoldFundsRequest(accountId, payment1, "PAY-PG-FIN", 302.50m),
            PayLinkTestContext.AgentActor);
        Assert.True(hold1.IsSuccess);
        Assert.Equal(397.50m, hold1.Value!.AvailableBalance);
        Assert.Equal(302.50m, hold1.Value.HeldBalance);

        var agentBefore = (await fixture.WalletService.GetWalletBalanceAsync(PayLinkTestContext.DemoAgentAccountId)).Value!.AvailableBalance;

        var finalize = await fixture.WalletService.FinalizeHoldAsync(
            new FinalizeHoldRequest(accountId, PayLinkTestContext.DemoAgentUserId, payment1, "PAY-PG-FIN", 300.00m, 2.50m, 1.00m),
            RequestActor.System);
        Assert.True(finalize.IsSuccess);
        Assert.Equal(397.50m, finalize.Value!.AvailableBalance);
        Assert.Equal(0.00m, finalize.Value.HeldBalance);

        var hold2 = await fixture.WalletService.HoldFundsAsync(
            new HoldFundsRequest(accountId, payment2, "PAY-PG-REL", 102.50m),
            customerActor);
        Assert.True(hold2.IsSuccess);

        var release = await fixture.WalletService.ReleaseHoldAsync(
            new ReleaseHoldRequest(accountId, payment2, "PAY-PG-REL", 102.50m, "AquaCo refused"),
            RequestActor.System);
        Assert.True(release.IsSuccess);
        Assert.Equal(397.50m, release.Value!.AvailableBalance);
        Assert.Equal(0.00m, release.Value.HeldBalance);

        // Verify persistence using a brand-new PostgresPayLinkStore instance
        var freshStore = new PostgresPayLinkStore(fixture.ConnectionString);
        var persistedBalance = await freshStore.GetWalletBalanceAsync(accountId);
        Assert.NotNull(persistedBalance);
        Assert.Equal(397.50m, persistedBalance!.AvailableBalance);
        Assert.Equal(0.00m, persistedBalance.HeldBalance);

        var agentAfter = (await freshStore.GetWalletBalanceAsync(PayLinkTestContext.DemoAgentAccountId))!.AvailableBalance;
        Assert.Equal(agentBefore + 1.00m, agentAfter);

        var history = await freshStore.GetLedgerHistoryAsync(accountId, 1, 10);
        Assert.Equal(7, history.TotalCount); // TopUpCard, TopUpAgentCash, Hold1, FinalCharge, FeeIncome, Hold2, ReleaseHold
    }

    [SkippableFact]
    public async Task PostgresStore_HardCase4_ParallelHolds_NeverGoNegative()
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason);

        var reg = await fixture.WalletService.RegisterCustomerAsync(
            new RegisterCustomerRequest("Postgres Concurrency", UniquePhone(), "StrongPass1"));
        Assert.True(reg.IsSuccess);

        var accountId = reg.Value!.AccountId;
        var walletId = reg.Value.Wallet.WalletId;
        var customerActor = new RequestActor(reg.Value.UserId, "Customer", "Customer");

        var topUp = await fixture.WalletService.TopUpByCardAsync(
            accountId,
            new CardTopUpRequest(400.00m, "4111111111114242"),
            customerActor);
        Assert.True(topUp.IsSuccess);

        const int parallelRequests = 25;
        var paymentSpecs = Enumerable.Range(1, parallelRequests)
            .Select(i => (Id: Guid.NewGuid(), Ref: $"PAY-PG-CONC-{i:D2}-{Guid.NewGuid():N}"[..24]))
            .ToArray();

        foreach (var spec in paymentSpecs)
        {
            await InsertPaymentRowAsync(spec.Id, spec.Ref, accountId, null, 350.00m, 2.50m, 0.00m, "Initiated", DateTime.UtcNow);
        }

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = paymentSpecs.Select(async spec =>
        {
            await gate.Task;
            return await fixture.WalletService.HoldFundsAsync(
                new HoldFundsRequest(accountId, spec.Id, spec.Ref, 352.50m),
                customerActor);
        }).ToArray();

        gate.SetResult();
        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, results.Count(r => r.IsSuccess));
        Assert.Equal(parallelRequests - 1, results.Count(r => !r.IsSuccess && r.ErrorCode == "InsufficientFunds"));

        var finalBalance = (await fixture.WalletService.GetWalletBalanceAsync(accountId)).Value!;
        Assert.Equal(47.50m, finalBalance.AvailableBalance);
        Assert.Equal(352.50m, finalBalance.HeldBalance);

        // Verify 1-to-1 LedgerEntry <-> AuditRecord invariant directly in PostgreSQL
        await using var conn = new NpgsqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT COUNT(l."Id"), COUNT(a."Id")
            FROM "LedgerEntries" l
            LEFT JOIN "AuditRecords" a ON a."LedgerEntryId" = l."Id"
            WHERE l."WalletId" = @wid;
            """, conn);
        cmd.Parameters.AddWithValue("wid", walletId);
        await using var reader = await cmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(2, reader.GetInt64(0)); // TopUp + 1 Hold
        Assert.Equal(2, reader.GetInt64(1)); // Both have matching AuditRecord
    }

    [SkippableFact]
    public async Task PostgresStore_SupportRefundRequestApprovalAndDailyTotals_PersistCorrectly()
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason);

        var reg = await fixture.WalletService.RegisterCustomerAsync(
            new RegisterCustomerRequest("Refund & Report User", UniquePhone(), "StrongPass1"));
        Assert.True(reg.IsSuccess);
        var accountId = reg.Value!.AccountId;
        var customerActor = new RequestActor(reg.Value.UserId, "Customer", "Customer");

        var reportDate = new DateOnly(2026, 12, 18);
        var insideDayUtc = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

        var completedRef = $"PAY-PG-RFD-{Guid.NewGuid():N}"[..20];
        var failedRef = $"PAY-PG-FLD-{Guid.NewGuid():N}"[..20];

        await InsertPaymentRowAsync(Guid.NewGuid(), completedRef, accountId, PayLinkTestContext.DemoAgentAccountId, 200.00m, 2.50m, 1.00m, "Completed", insideDayUtc, "01001234567");
        await InsertPaymentRowAsync(Guid.NewGuid(), failedRef, accountId, null, 80.00m, 2.50m, 0.00m, "Failed", insideDayUtc.AddMinutes(5), "01001234567", serviceId: Guid.Parse("33333333-3333-3333-3333-333333333302"));

        // Support search masks identifier
        var search = await fixture.SupportService.SearchPaymentByReferenceAsync(completedRef, PayLinkTestContext.SupportActor);
        Assert.True(search.IsSuccess);
        Assert.Equal("0100****567", search.Value!.Payment.CustomerIdentifierMasked);

        // Daily totals report (FR-28) before refund
        var totals = await fixture.AuditService.GetDailyTotalsAsync(PayLinkTestContext.AdminActor, reportDate);
        Assert.True(totals.IsSuccess);
        Assert.True(totals.Value!.CompletedPaymentCount >= 1);
        Assert.True(totals.Value.FailedPaymentCount >= 1);
        Assert.Contains(totals.Value.ByBiller, b => b.BillerCode == "ELECTROCO" && b.CompletedVolume >= 200.00m);
        Assert.Contains(totals.Value.ByBiller, b => b.BillerCode == "AQUACO" && b.FailedCount >= 1);

        // Customer refund request (FR-27)
        var refundReq = await fixture.SupportService.RequestCustomerRefundAsync(
            completedRef,
            new CustomerRefundRequestInput("Biller did not apply credit"),
            customerActor);
        Assert.True(refundReq.IsSuccess);
        Assert.Equal(RefundRequestStatus.Pending, refundReq.Value!.Status);

        var dupRefundReq = await fixture.SupportService.RequestCustomerRefundAsync(
            completedRef,
            new CustomerRefundRequestInput("Duplicate request"),
            customerActor);
        Assert.False(dupRefundReq.IsSuccess);
        Assert.Equal(409, dupRefundReq.HttpStatus);

        // Support approves refund -> wallet credited, payment becomes Refunded, RefundRequest becomes Approved
        var approve = await fixture.SupportService.ApproveCompletedPaymentRefundAsync(
            completedRef,
            new ApproveRefundRequest("Approved after verification"),
            PayLinkTestContext.SupportActor);
        Assert.True(approve.IsSuccess);
        Assert.Equal(202.50m, approve.Value!.UpdatedBalance.AvailableBalance);

        var requests = await fixture.SupportService.GetRefundRequestsAsync(RefundRequestStatus.Approved, PayLinkTestContext.SupportActor);
        Assert.True(requests.IsSuccess);
        Assert.Contains(requests.Value!, r => r.PaymentReference == completedRef && r.Status == RefundRequestStatus.Approved);

        // Block & unblock account persistence
        var block = await fixture.SupportService.BlockAccountAsync(accountId, new AccountBlockActionRequest("Audit check"), PayLinkTestContext.SupportActor);
        Assert.True(block.IsSuccess);
        var unblock = await fixture.SupportService.UnblockAccountAsync(accountId, new AccountBlockActionRequest("Cleared"), PayLinkTestContext.SupportActor);
        Assert.True(unblock.IsSuccess);
    }

    [SkippableFact]
    public async Task PostgresBackedApi_HealthDbAndEndToEndHttpFlow_PersistInPostgreSQL()
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason);

        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = fixture.ConnectionString
                });
            });

            // The host configuration override above makes /health/db check the isolated fixture DB.
            // Explicitly replace the store as well, because Program's early startup configuration can
            // otherwise select the in-memory store before WebApplicationFactory applies test config.
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPayLinkStore>();
                services.AddSingleton<IPayLinkStore>(new PostgresPayLinkStore(fixture.ConnectionString));
            });
        });

        using var client = factory.CreateClient();

        var dbHealth = await client.GetAsync("/health/db");
        Assert.Equal(HttpStatusCode.OK, dbHealth.StatusCode);
        var dbPayload = await dbHealth.Content.ReadAsStringAsync();
        Assert.Contains("\"up\"", dbPayload);

        var registerResp = await client.PostAsJsonAsync("/api/v1/accounts/register", new
        {
            fullName = "HTTP Postgres User",
            phoneNumber = UniquePhone(),
            password = "StrongPassword1"
        });
        Assert.Equal(HttpStatusCode.Created, registerResp.StatusCode);
        var profile = await registerResp.Content.ReadFromJsonAsync<AccountProfileResponse>(JsonOptions);
        Assert.NotNull(profile);

        using var topUpReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/accounts/{profile!.AccountId}/wallet/topups/card")
        {
            Content = JsonContent.Create(new { amount = 750.00m, cardNumber = "4111111111118888" })
        };
        topUpReq.Headers.Add("X-User-Id", profile.UserId.ToString());
        topUpReq.Headers.Add("X-User-Role", "Customer");
        var topUpResp = await client.SendAsync(topUpReq);
        Assert.Equal(HttpStatusCode.OK, topUpResp.StatusCode);

        // Verify persisted in PostgreSQL outside the HTTP pipeline
        var freshStore = new PostgresPayLinkStore(fixture.ConnectionString);
        var balance = await freshStore.GetWalletBalanceAsync(profile.AccountId);
        Assert.NotNull(balance);
        Assert.Equal(750.00m, balance!.AvailableBalance);

        // Verify FR-28 daily totals endpoint over HTTP
        using var dailyReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/reports/daily-totals?date=2026-12-18");
        dailyReq.Headers.Add("X-User-Id", "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1");
        var dailyResp = await client.SendAsync(dailyReq);
        Assert.Equal(HttpStatusCode.OK, dailyResp.StatusCode);
    }

    private async Task InsertPaymentRowAsync(
        Guid paymentId,
        string paymentRef,
        Guid customerAccountId,
        Guid? agentAccountId,
        decimal principal,
        decimal fee,
        decimal commission,
        string state,
        DateTime createdAtUtc,
        string maskedIdentifier = "1234****56",
        Guid? serviceId = null)
    {
        await using var conn = new NpgsqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO "Payments" (
                "Id", "PaymentReference", "BillerReference", "CustomerAccountId", "InitiatingAgentAccountId",
                "ServiceId", "CustomerIdentifierMasked", "CustomerInputEncrypted",
                "PrincipalAmount", "FeeAmount", "TotalAmount", "AgentCommissionAmount",
                "State", "CreatedAtUtc", "UpdatedAtUtc"
            )
            VALUES (
                @id, @payRef, @billerRef, @custAcc, @agentAcc,
                @serviceId, @masked, 'ENC_TEST',
                @principal, @fee, @total, @comm,
                @state, @createdAt, @createdAt
            )
            ON CONFLICT ("Id") DO NOTHING;
            """, conn);
        cmd.Parameters.AddWithValue("id", paymentId);
        cmd.Parameters.AddWithValue("payRef", paymentRef);
        cmd.Parameters.AddWithValue("billerRef", $"BLR-{paymentRef}");
        cmd.Parameters.AddWithValue("custAcc", customerAccountId);
        cmd.Parameters.AddWithValue("agentAcc", (object?)agentAccountId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("serviceId", serviceId ?? Guid.Parse("33333333-3333-3333-3333-333333333301"));
        cmd.Parameters.AddWithValue("masked", maskedIdentifier);
        cmd.Parameters.AddWithValue("principal", principal);
        cmd.Parameters.AddWithValue("fee", fee);
        cmd.Parameters.AddWithValue("total", principal + fee);
        cmd.Parameters.AddWithValue("comm", commission);
        cmd.Parameters.AddWithValue("state", state);
        cmd.Parameters.AddWithValue("createdAt", createdAtUtc);
        await cmd.ExecuteNonQueryAsync();
    }
}
