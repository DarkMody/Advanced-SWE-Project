using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PayLink.Api.Database;
using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Modules.Audit;
using PayLink.Api.Modules.BillerCatalog;
using PayLink.Api.Modules.Support;
using PayLink.Api.Persistence;

namespace PayLink.Tests;

public sealed class PostgresTestFixture : IAsyncLifetime
{
    public const string EnvVarName = "PAYLINK_TEST_POSTGRES_CONNECTION";
    private const string DefaultLocalConnection = "Host=localhost;Port=5432;Database=paylink;Username=paylink;Password=change_me;Timeout=2";

    private string? _adminConnectionString;
    private string? _createdDatabaseName;

    public bool IsAvailable { get; private set; }
    public string SkipReason { get; private set; } = string.Empty;
    public string ConnectionString { get; private set; } = string.Empty;

    public PostgresPayLinkStore Store { get; private set; } = null!;
    public AuditService AuditService { get; private set; } = null!;
    public AccountsAndWalletService WalletService { get; private set; } = null!;
    public BillerCatalogService CatalogService { get; private set; } = null!;
    public SupportService SupportService { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var explicitCs = Environment.GetEnvironmentVariable(EnvVarName);
        var baseCs = string.IsNullOrWhiteSpace(explicitCs) ? DefaultLocalConnection : explicitCs.Trim();

        try
        {
            await using var probeConn = new NpgsqlConnection(baseCs);
            await probeConn.OpenAsync();
        }
        catch (Exception ex) when (string.IsNullOrWhiteSpace(explicitCs))
        {
            IsAvailable = false;
            SkipReason = $"PostgreSQL not reachable locally ({ex.Message}). Start 'docker compose up -d db' or set {EnvVarName} to run PostgreSQL integration tests.";
            return;
        }

        _adminConnectionString = baseCs;
        var builder = new NpgsqlConnectionStringBuilder(baseCs);
        var isolatedDb = $"paylink_it_{Guid.NewGuid():N}";

        try
        {
            await using var adminConn = new NpgsqlConnection(baseCs);
            await adminConn.OpenAsync();
            await using var createCmd = new NpgsqlCommand($"""CREATE DATABASE "{isolatedDb}";""", adminConn);
            await createCmd.ExecuteNonQueryAsync();

            _createdDatabaseName = isolatedDb;
            builder.Database = isolatedDb;
            ConnectionString = builder.ConnectionString;
        }
        catch (PostgresException)
        {
            // Fall back to the configured database if CREATEDB permission is unavailable.
            ConnectionString = baseCs;
        }

        var migrator = new DatabaseMigrator(ConnectionString, NullLogger<DatabaseMigrator>.Instance);
        await migrator.MigrateAsync();

        Store = new PostgresPayLinkStore(ConnectionString);
        AuditService = new AuditService(Store);
        WalletService = new AccountsAndWalletService(Store, AuditService);
        CatalogService = new BillerCatalogService(Store, AuditService);
        SupportService = new SupportService(Store, AuditService);
        IsAvailable = true;
    }

    public async Task DisposeAsync()
    {
        if (!string.IsNullOrWhiteSpace(_createdDatabaseName) && !string.IsNullOrWhiteSpace(_adminConnectionString))
        {
            NpgsqlConnection.ClearAllPools();
            try
            {
                await using var adminConn = new NpgsqlConnection(_adminConnectionString);
                await adminConn.OpenAsync();

                await using (var terminateCmd = new NpgsqlCommand("""
                    SELECT pg_terminate_backend(pid)
                    FROM pg_stat_activity
                    WHERE datname = @dbName AND pid <> pg_backend_pid();
                    """, adminConn))
                {
                    terminateCmd.Parameters.AddWithValue("dbName", _createdDatabaseName);
                    await terminateCmd.ExecuteNonQueryAsync();
                }

                await using var dropCmd = new NpgsqlCommand($"""DROP DATABASE IF EXISTS "{_createdDatabaseName}";""", adminConn);
                await dropCmd.ExecuteNonQueryAsync();
            }
            catch
            {
                // Best-effort cleanup of ephemeral test database
            }
        }
    }
}
