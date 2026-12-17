using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace PayLink.Api.Modules.Notifications.Eventing;

/// <summary>
/// Redis Streams broker. Publishing is XADD; each consumer group reads with XREADGROUP and acknowledges with XACK.
/// A message that was read but not acknowledged (the consumer crashed or the handler threw) stays in the group's
/// pending list and is read again, so nothing is lost; a message that keeps failing goes to "&lt;stream&gt;.dead".
/// </summary>
public sealed class RedisEventBus : IEventBus, IAsyncDisposable
{
    private const int MaxHandlerFailures = 5;
    private const string PayloadField = "payload";

    private readonly Lazy<Task<ConnectionMultiplexer>> _connection;
    private readonly ILogger<RedisEventBus> _logger;
    private readonly Dictionary<string, int> _failures = [];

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
        var db = await DatabaseAsync();
        await db.StreamAddAsync(stream, PayloadField, payload, maxLength: 100_000, useApproximateMaxLength: true);
    }

    public async Task SubscribeAsync(
        string stream, string group, string consumer, Func<string, CancellationToken, Task> handler, CancellationToken ct)
    {
        var db = await DatabaseAsync();
        await EnsureGroupAsync(db, stream, group, ct);

        // First read this consumer's own unacknowledged messages ("0"), then only new ones (">").
        var readingPending = true;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                RedisValue position = readingPending ? "0" : StreamPosition.NewMessages;
                var entries = await db.StreamReadGroupAsync(stream, group, consumer, position, count: 20);
                if (entries.Length == 0)
                {
                    readingPending = false;
                    await Task.Delay(200, ct);
                    continue;
                }

                foreach (var entry in entries)
                {
                    if (!await HandleAsync(db, stream, group, entry, handler, ct))
                        readingPending = true; // look at the pending list again after a failure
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
        try
        {
            await handler(payload, ct);
            await db.StreamAcknowledgeAsync(stream, group, entry.Id);
            _failures.Remove(id);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var failures = _failures.GetValueOrDefault(id) + 1;
            _failures[id] = failures;
            _logger.LogWarning(exception, "Handler failed for {Id} (failure {Failures} of {Max}).", id, failures, MaxHandlerFailures);

            if (failures >= MaxHandlerFailures)
            {
                // Poison message: park it so the stream keeps moving.
                await db.StreamAddAsync(stream + ".dead", PayloadField, payload);
                await db.StreamAcknowledgeAsync(stream, group, entry.Id);
                _failures.Remove(id);
                _logger.LogError("Message {Id} moved to {Stream}.dead after {Max} failures.", id, stream, MaxHandlerFailures);
                return true;
            }

            await DelayQuietly(TimeSpan.FromSeconds(1), ct);
            return false;
        }
    }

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
