using Npgsql;

namespace PayLink.Api.Modules.Notifications;

/// <summary>Notifications and NotificationAttempts tables (migrations 003 and 006).</summary>
public sealed class PostgresNotificationStore(string connectionString) : INotificationStore
{
    private const string Columns =
        "\"Id\", \"UserId\", \"PaymentId\", \"Channel\", \"EventType\", \"RenderedBody\", \"Status\", \"AttemptCount\", \"NextRetryAtUtc\", \"CreatedAtUtc\"";

    public async Task<bool> TryCreateAsync(NotificationRecord n, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        // Migration 006 adds a unique index on (PaymentId, EventType, Channel): a duplicate is silently skipped.
        await using var command = new NpgsqlCommand($"""
            INSERT INTO "Notifications" ({Columns})
            VALUES (@id, @user, @payment, @channel, @event, @body, @status, @count, @next, @created)
            ON CONFLICT DO NOTHING;
            """, conn);
        command.Parameters.AddWithValue("id", n.Id);
        command.Parameters.AddWithValue("user", n.UserId);
        command.Parameters.AddWithValue("payment", (object?)n.PaymentId ?? DBNull.Value);
        command.Parameters.AddWithValue("channel", n.Channel);
        command.Parameters.AddWithValue("event", n.EventType);
        command.Parameters.AddWithValue("body", n.RenderedBody);
        command.Parameters.AddWithValue("status", n.Status);
        command.Parameters.AddWithValue("count", n.AttemptCount);
        command.Parameters.AddWithValue("next", (object?)n.NextRetryAtUtc ?? DBNull.Value);
        command.Parameters.AddWithValue("created", n.CreatedAtUtc);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<IReadOnlyList<NotificationRecord>> GetDueAsync(DateTime nowUtc, int limit, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var command = new NpgsqlCommand($"""
            SELECT {Columns} FROM "Notifications"
            WHERE "Status" = 'Pending' AND "NextRetryAtUtc" <= @now
            ORDER BY "NextRetryAtUtc" LIMIT @limit;
            """, conn);
        command.Parameters.AddWithValue("now", nowUtc);
        command.Parameters.AddWithValue("limit", limit);
        return await ReadAsync(command, ct);
    }

    public async Task RecordAttemptAsync(NotificationRecord updated, NotificationAttemptRecord attempt, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var update = new NpgsqlCommand("""
            UPDATE "Notifications" SET "Status" = @status, "AttemptCount" = @count, "NextRetryAtUtc" = @next
            WHERE "Id" = @id;
            """, conn, tx))
        {
            update.Parameters.AddWithValue("status", updated.Status);
            update.Parameters.AddWithValue("count", updated.AttemptCount);
            update.Parameters.AddWithValue("next", (object?)updated.NextRetryAtUtc ?? DBNull.Value);
            update.Parameters.AddWithValue("id", updated.Id);
            await update.ExecuteNonQueryAsync(ct);
        }

        await using (var insert = new NpgsqlCommand("""
            INSERT INTO "NotificationAttempts"
                ("Id", "NotificationId", "AttemptNumber", "IsSuccess", "IsPermanentError", "ErrorMessage", "AttemptedAtUtc")
            VALUES (@id, @notification, @number, @ok, @permanent, @error, @at);
            """, conn, tx))
        {
            insert.Parameters.AddWithValue("id", attempt.Id);
            insert.Parameters.AddWithValue("notification", attempt.NotificationId);
            insert.Parameters.AddWithValue("number", attempt.AttemptNumber);
            insert.Parameters.AddWithValue("ok", attempt.IsSuccess);
            insert.Parameters.AddWithValue("permanent", attempt.IsPermanentError);
            insert.Parameters.AddWithValue("error", (object?)Truncate(attempt.ErrorMessage, 255) ?? DBNull.Value);
            insert.Parameters.AddWithValue("at", attempt.AttemptedAtUtc);
            await insert.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<NotificationRecord>> GetForPaymentAsync(Guid paymentId, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var command = new NpgsqlCommand(
            $"SELECT {Columns} FROM \"Notifications\" WHERE \"PaymentId\" = @payment ORDER BY \"CreatedAtUtc\";", conn);
        command.Parameters.AddWithValue("payment", paymentId);
        return await ReadAsync(command, ct);
    }

    public async Task<IReadOnlyList<NotificationAttemptRecord>> GetAttemptsAsync(Guid notificationId, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT "Id", "NotificationId", "AttemptNumber", "IsSuccess", "IsPermanentError", "ErrorMessage", "AttemptedAtUtc"
            FROM "NotificationAttempts" WHERE "NotificationId" = @id ORDER BY "AttemptNumber";
            """, conn);
        command.Parameters.AddWithValue("id", notificationId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var attempts = new List<NotificationAttemptRecord>();
        while (await reader.ReadAsync(ct))
        {
            attempts.Add(new NotificationAttemptRecord(reader.GetGuid(0), reader.GetGuid(1), reader.GetInt32(2),
                reader.GetBoolean(3), reader.GetBoolean(4), reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetDateTime(6)));
        }

        return attempts;
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken ct)
    {
        var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        return conn;
    }

    private static async Task<IReadOnlyList<NotificationRecord>> ReadAsync(NpgsqlCommand command, CancellationToken ct)
    {
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<NotificationRecord>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new NotificationRecord
            {
                Id = reader.GetGuid(0),
                UserId = reader.GetGuid(1),
                PaymentId = reader.IsDBNull(2) ? null : reader.GetGuid(2),
                Channel = reader.GetString(3),
                EventType = reader.GetString(4),
                RenderedBody = reader.GetString(5),
                Status = reader.GetString(6),
                AttemptCount = reader.GetInt32(7),
                NextRetryAtUtc = reader.IsDBNull(8) ? null : reader.GetDateTime(8),
                CreatedAtUtc = reader.GetDateTime(9)
            });
        }

        return rows;
    }

    private static string? Truncate(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..max];
}
