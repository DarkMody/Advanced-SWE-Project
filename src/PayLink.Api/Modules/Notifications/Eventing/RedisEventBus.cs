using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace PayLink.Api.Modules.Notifications.Eventing;

/// <summary>
/// Redis Streams broker. Publishing is XADD; consumers use a group and acknowledge successful messages with XACK.
/// Pending messages abandoned by an old consumer are reclaimed with XAUTOCLAIM after the idle threshold. Handler
/// failure counts live in Redis (not process memory), so restarts do not reset poison-message protection.
/// </summary>
public sealed class RedisEventBus : IEventBus, IAsyncDisposable
{
    private const int MaxHandlerFailures = 5;
    private const long ReclaimAfterMilliseconds = 60_000;
    private const int ReadBatchSize = 20;
    private static readonly TimeSpan FailureCounterTtl = TimeSpan.FromDays(30);
    private const string PayloadField = "payload";

    private readonly Lazy<Task<ConnectionMultiplexer>> _connection;
    private readonly ILogger<RedisEventBus> _logger;

    public RedisEventBus(string connectionString, ILogger<RedisEventBus> logger)
    {
        _logger = logger;
        var options = ConfigurationOptions.Parse(connectionString);
        // The application must start, and payments must work, even when Redis is not reachable yet or goes down.
        options.AbortOnConnectFail = false;
        options.ConnectTimeout = 3000;
        options.AsyncTimeout = 3000;
        _connection = new Lazy<Task<ConnectionMultiplexer>>(() => ConnectionMultiplexer.ConnectAsync(options));
    }

    private async Task<IDatabase> DatabaseAsync() => (await _connection.Value).GetDatabase();

    public async Task PublishAsync(string stream, string payload, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var db = await DatabaseAsync();
        await db.StreamAddAsync(stream, PayloadField, payload, maxLength: 100_000, useApproximateMaxLength: true);
    }

    public async Task SubscribeAsync(
        string stream, string group, string consumer, Func<string, CancellationToken, Task> handler, CancellationToken ct)
    {
        var db = await DatabaseAsync();
        await EnsureGroupAsync(db, stream, group, ct);

        // XAUTOCLAIM recovers entries held by consumers from previous process instances. The cursor is advanced
        // one page at a time so a large pending list cannot block new messages indefinitely.
        RedisValue claimCursor = "0-0";
        var readingPending = true;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var claimed = await db.StreamAutoClaimAsync(
                    stream, group, consumer, ReclaimAfterMilliseconds, claimCursor, count: ReadBatchSize);
                claimCursor = claimed.NextStartId;

                if (claimed.ClaimedEntries.Length > 0)
                {
                    foreach (var entry in claimed.ClaimedEntries)
                    {
                        if (!await HandleAsync(db, stream, group, entry, handler, ct))
                            readingPending = true;
                    }

                    // Finish scanning the current PEL page before asking for new messages.
                    if (claimCursor != "0-0")
                        continue;

                    // Let the next iteration start a fresh sweep; own pending entries are read below.
                    claimCursor = "0-0";
                }
                else if (claimCursor != "0-0")
                {
                    continue;
                }
                else
                {
                    claimCursor = "0-0";
                }

                // First read this consumer's unacknowledged entries ("0"), then only new ones (">").
                RedisValue position = readingPending ? "0" : StreamPosition.NewMessages;
                var entries = await db.StreamReadGroupAsync(stream, group, consumer, position, count: ReadBatchSize);
                if (entries.Length == 0)
                {
                    readingPending = false;
                    await Task.Delay(200, ct);
                    continue;
                }

                // If a full page was returned, there may be more pending items for this consumer.
                // Keep reading the pending list until it is drained; otherwise an old page could starve.
                readingPending = entries.Length == ReadBatchSize;
                foreach (var entry in entries)
                {
                    if (!await HandleAsync(db, stream, group, entry, handler, ct))
                        readingPending = true;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Redis read failed on stream {Stream}; retrying in 2 seconds.", stream);
                readingPending = true;
                await DelayQuietly(TimeSpan.FromSeconds(2), ct);
            }
        }
    }

    private async Task<bool> HandleAsync(
        IDatabase db, string stream, string group, StreamEntry entry, Func<string, CancellationToken, Task> handler, CancellationToken ct)
    {
        var payload = entry.Values.FirstOrDefault(v => v.Name == PayloadField).Value.ToString();
        var id = entry.Id.ToString();
        var failureKey = FailureCounterKey(stream, group, id);
        try
        {
            await handler(payload, ct);
            await db.StreamAcknowledgeAsync(stream, group, entry.Id);
            await db.KeyDeleteAsync(failureKey);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Persist the delivery count; in-memory counters would reset whenever a worker is restarted.
            var failures = await db.StringIncrementAsync(failureKey);
            await db.KeyExpireAsync(failureKey, FailureCounterTtl);
            _logger.LogWarning(exception, "Handler failed for {Id} (failure {Failures} of {Max}).", id, failures, MaxHandlerFailures);

            if (failures >= MaxHandlerFailures)
            {
                // Keep the original source ID and consumer group so an operator can trace the dead letter.
                await db.StreamAddAsync(stream + ".dead",
                [
                    new NameValueEntry(PayloadField, payload),
                    new NameValueEntry("sourceId", id),
                    new NameValueEntry("consumerGroup", group),
                    new NameValueEntry("failedAttempts", failures),
                    new NameValueEntry("error", exception.Message)
                ]);
                await db.StreamAcknowledgeAsync(stream, group, entry.Id);
                await db.KeyDeleteAsync(failureKey);
                _logger.LogError("Message {Id} moved to {Stream}.dead after {Max} failures.", id, stream, MaxHandlerFailures);
                return true;
            }

            await DelayQuietly(TimeSpan.FromSeconds(1), ct);
            return false;
        }
    }

    private static RedisKey FailureCounterKey(string stream, string group, string id) =>
        $"{stream}:consumer:{group}:message:{id}:handler-failures";

    private async Task EnsureGroupAsync(IDatabase db, string stream, string group, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Start at the beginning, so events published before the consumer first started are not missed.
                await db.StreamCreateConsumerGroupAsync(stream, group, StreamPosition.Beginning, createStream: true);
                return;
            }
            catch (RedisServerException exception) when (exception.Message.StartsWith("BUSYGROUP", StringComparison.Ordinal))
            {
                return; // the group already exists
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogWarning(exception, "Redis is not ready; retrying in 2 seconds.");
                await DelayQuietly(TimeSpan.FromSeconds(2), ct);
            }
        }
    }

    private static async Task DelayQuietly(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, ct);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection.IsValueCreated)
            await (await _connection.Value).DisposeAsync();
    }
}
