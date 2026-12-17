using System.Collections.Concurrent;
using System.Net.Mail;
using Microsoft.Extensions.Logging;
using PayLink.Api.Shared;

namespace PayLink.Api.Modules.Notifications.Channels;

/// <summary>Runtime switch to simulate a provider outage (hard case 5). Starts from configuration.</summary>
public sealed class ProviderSwitch(bool down)
{
    private volatile bool _down = down;

    public bool IsDown
    {
        get => _down;
        set => _down = value;
    }
}

public sealed record SentMessage(string To, string Body, DateTime AtUtc);

/// <summary>Stands in for a real SMS gateway. Fails with a temporary error while the switch says "down".</summary>
public sealed class MockSmsProvider(ProviderSwitch outage, TimeProvider clock, ILogger<MockSmsProvider> logger) : ISmsProvider
{
    private const int Keep = 200;
    private readonly ConcurrentQueue<SentMessage> _sent = new();

    /// <summary>The last messages that were accepted (for tests and for the demo).</summary>
    public IReadOnlyCollection<SentMessage> Sent => _sent.ToArray();

    public Task<DeliveryResult> SendAsync(string phoneNumber, string body, CancellationToken ct)
    {
        if (outage.IsDown)
            return Task.FromResult(DeliveryResult.Temporary("SMS provider is unavailable."));

        if (phoneNumber.Length < 8)
            return Task.FromResult(DeliveryResult.Permanent("Invalid phone number."));

        _sent.Enqueue(new SentMessage(phoneNumber, body, clock.GetUtcNow().UtcDateTime));
        while (_sent.Count > Keep && _sent.TryDequeue(out _)) { }
        logger.LogInformation("SMS to {Phone}: {Body}", MaskingHelper.MaskIdentifier(phoneNumber), body);
        return Task.FromResult(DeliveryResult.Ok);
    }
}

/// <summary>Stands in for a push service (Firebase and similar).</summary>
public sealed class MockPushProvider(TimeProvider clock, ILogger<MockPushProvider> logger) : IPushProvider
{
    private const int Keep = 200;
    private readonly ConcurrentQueue<SentMessage> _sent = new();

    public IReadOnlyCollection<SentMessage> Sent => _sent.ToArray();

    public Task<DeliveryResult> SendAsync(Guid userId, string body, CancellationToken ct)
    {
        _sent.Enqueue(new SentMessage(userId.ToString(), body, clock.GetUtcNow().UtcDateTime));
        while (_sent.Count > Keep && _sent.TryDequeue(out _)) { }
        logger.LogInformation("Push to user {UserId}: {Body}", userId, body);
        return Task.FromResult(DeliveryResult.Ok);
    }
}


/// <summary>In-memory stand-in for an email provider. It validates recipients and records accepted messages.</summary>
public sealed class MockEmailProvider(TimeProvider clock, ILogger<MockEmailProvider> logger) : IEmailProvider
{
    private const int Keep = 200;
    private readonly ConcurrentQueue<SentMessage> _sent = new();

    public IReadOnlyCollection<SentMessage> Sent => _sent.ToArray();

    public Task<DeliveryResult> SendAsync(string emailAddress, string body, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!MailAddress.TryCreate(emailAddress, out var address) ||
            !string.Equals(address.Address, emailAddress, StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(DeliveryResult.Permanent("Invalid email address."));

        _sent.Enqueue(new SentMessage(address.Address, body, clock.GetUtcNow().UtcDateTime));
        while (_sent.Count > Keep && _sent.TryDequeue(out _)) { }
        logger.LogInformation("Email notification accepted for {EmailDomain}.", address.Host);
        return Task.FromResult(DeliveryResult.Ok);
    }
}
