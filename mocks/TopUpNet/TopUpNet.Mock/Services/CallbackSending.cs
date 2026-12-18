using TopUpNet.Mock.Dtos;
using TopUpNet.Mock.Models;

namespace TopUpNet.Mock.Services;

public interface ICallbackSender
{
    Task SendAsync(string url, CallbackPayload payload, CancellationToken ct);
}

public sealed class HttpCallbackSender(IHttpClientFactory httpClientFactory, ILogger<HttpCallbackSender> logger) : ICallbackSender
{
    public async Task SendAsync(string url, CallbackPayload payload, CancellationToken ct)
    {
        using var client = httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(10);
        using var response = await client.PostAsJsonAsync(url, payload, ct);
        logger.LogInformation("Callback {Reference} {Status} -> {Url}: HTTP {Code}", payload.Reference, payload.Status, url, (int)response.StatusCode);
    }
}

public sealed class CallbackDispatcher(ICallbackSender sender, IHostApplicationLifetime lifetime, ILogger<CallbackDispatcher> logger)
{
    public void Schedule(TopUpRecord record, int delayMs, bool duplicate)
    {
        var ct = lifetime.ApplicationStopping;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0) await Task.Delay(delayMs, ct);
                var payload = new CallbackPayload(record.Reference, record.TopUpNetReference, record.FinalStatus, record.FailureReason, record.CompleteAt);
                await sender.SendAsync(record.CallbackUrl, payload, ct);
                if (duplicate) await sender.SendAsync(record.CallbackUrl, payload, ct);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { logger.LogWarning(ex, "Callback for {Reference} to {Url} failed", record.Reference, record.CallbackUrl); }
        });
    }
}
