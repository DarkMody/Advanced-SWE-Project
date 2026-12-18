using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace PayLink.Api.Modules.Notifications.Eventing;

/// <summary>Single-process broker with the same contract as the Redis one. One consumer per stream.</summary>
public sealed class InMemoryEventBus(ILogger<InMemoryEventBus> logger) : IEventBus
{
    private const int MaxHandlerFailures = 5;
    private readonly ConcurrentDictionary<string, Channel<string>> _streams = new();

    private Channel<string> StreamFor(string stream) =>
        _streams.GetOrAdd(stream, _ => Channel.CreateUnbounded<string>());

    public async Task PublishAsync(string stream, string payload, CancellationToken ct) =>
        await StreamFor(stream).Writer.WriteAsync(payload, ct);

    public async Task SubscribeAsync(
        string stream, string group, string consumer, Func<string, CancellationToken, Task> handler, CancellationToken ct)
    {
        var reader = StreamFor(stream).Reader;
        try
        {
            await foreach (var payload in reader.ReadAllAsync(ct))
            {
                for (var attempt = 1; attempt <= MaxHandlerFailures; attempt++)
                {
                    try
                    {
                        await handler(payload, ct);
                        break;
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        logger.LogWarning(exception, "Event handler failed (attempt {Attempt} of {Max}).", attempt, MaxHandlerFailures);
                        if (attempt == MaxHandlerFailures)
                            logger.LogError("Event dropped after {Max} failures on stream {Stream}.", MaxHandlerFailures, stream);
                        else
                            await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), ct);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }
}
