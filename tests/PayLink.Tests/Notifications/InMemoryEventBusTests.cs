using Microsoft.Extensions.Logging.Abstractions;
using PayLink.Api.Modules.Notifications.Eventing;

namespace PayLink.Tests.Notifications;

public sealed class InMemoryEventBusTests
{
    [Fact]
    public async Task Messages_AreDeliveredInOrder()
    {
        var bus = new InMemoryEventBus(NullLogger<InMemoryEventBus>.Instance);
        var received = new List<string>();
        using var stop = new CancellationTokenSource();
        var consumer = bus.SubscribeAsync("s", "g", "c", (m, _) => { lock (received) received.Add(m); return Task.CompletedTask; }, stop.Token);

        await bus.PublishAsync("s", "one", default);
        await bus.PublishAsync("s", "two", default);
        for (var i = 0; i < 100 && received.Count < 2; i++)
            await Task.Delay(20);
        stop.Cancel();
        await consumer;

        Assert.Equal(["one", "two"], received);
    }

    [Fact]
    public async Task AFailingHandler_IsCalledAgainForTheSameMessage()
    {
        var bus = new InMemoryEventBus(NullLogger<InMemoryEventBus>.Instance);
        var calls = 0;
        using var stop = new CancellationTokenSource();
        var consumer = bus.SubscribeAsync("s", "g", "c", (_, _) => ++calls < 3 ? throw new InvalidOperationException("no") : Task.CompletedTask, stop.Token);

        await bus.PublishAsync("s", "x", default);
        for (var i = 0; i < 100 && calls < 3; i++)
            await Task.Delay(20);
        stop.Cancel();
        await consumer;

        Assert.Equal(3, calls);
    }
}
