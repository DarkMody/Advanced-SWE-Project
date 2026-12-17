using Npgsql;

namespace PayLink.Api.Database;

/// <summary>
/// Executes ordered SQL migration scripts idempotently against PostgreSQL.
/// </summary>
public sealed class DatabaseMigrator(string connectionString, ILogger<DatabaseMigrator> logger)
{
    public async Task MigrateAsync(CancellationToken ct = default)
    {
        var migrationsDir = Path.Combine(AppContext.BaseDirectory, "Database", "Migrations");
        if (!Directory.Exists(migrationsDir))
        {
            logger.LogWarning("Migrations directory not found at {Dir}", migrationsDir);
            return;
        }

        var files = Directory.GetFiles(migrationsDir, "*.sql")
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)
            .ToArray();

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);

        await using (var ensureTableCmd = new NpgsqlCommand("""
            CREATE TABLE IF NOT EXISTS "SchemaMigrations" (
                "Version" VARCHAR(150) PRIMARY KEY,
                "AppliedAtUtc" TIMESTAMPTZ(3) NOT NULL
            );
            """, conn))
        {
            await ensureTableCmd.ExecuteNonQueryAsync(ct);
        }

        var applied = new HashSet<string>(StringComparer.Ordinal);
        await using (var appliedCmd = new NpgsqlCommand("""SELECT "Version" FROM "SchemaMigrations";""", conn))
        await using (var reader = await appliedCmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                applied.Add(reader.GetString(0));
            }
        }

        foreach (var file in files)
        {
            var version = Path.GetFileName(file);
            if (applied.Contains(version))
            {
                continue;
            }

            var sql = await File.ReadAllTextAsync(file, ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            try
            {
                await using (var cmd = new NpgsqlCommand(sql, conn, tx))
                {
                    await cmd.ExecuteNonQueryAsync(ct);
                }

                await using (var recordCmd = new NpgsqlCommand("""
                    INSERT INTO "SchemaMigrations" ("Version", "AppliedAtUtc")
                    VALUES (@version, @appliedAtUtc);
                    """, conn, tx))
                {
                    recordCmd.Parameters.AddWithValue("version", version);
                    recordCmd.Parameters.AddWithValue("appliedAtUtc", DateTime.UtcNow);
                    await recordCmd.ExecuteNonQueryAsync(ct);
                }

                await tx.CommitAsync(ct);
                logger.LogInformation("Applied migration {Version}", version);
            }
            catch
            {
                await tx.RollbackAsync(ct);
                throw;
            }
        }
    }
}
