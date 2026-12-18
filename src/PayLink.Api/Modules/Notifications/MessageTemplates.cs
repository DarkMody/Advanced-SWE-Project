using System.Globalization;
using PayLink.Api.Modules.Notifications.Eventing;
using PayLink.Api.Payments;

namespace PayLink.Api.Modules.Notifications;

/// <summary>Turns a payment event into the text a customer reads. Templates have placeholders; no code builds messages by hand.</summary>
public interface IMessageTemplates
{
    /// <summary>The event type to store for a payment state, or null when that state sends nothing.</summary>
    string? EventTypeFor(PaymentState state);

    /// <summary>The message for this channel, or null when this channel is not used for this event.</summary>
    string? Render(string channel, PaymentStateChangedEvent paymentEvent);
}

public sealed class MessageTemplates : IMessageTemplates
{
    // (event type, channel) -> template. A missing pair means "do not send on this channel".
    private static readonly Dictionary<(string EventType, string Channel), string> Templates = new()
    {
        [(NotificationEventTypes.PaymentCompleted, NotificationChannels.Sms)] =
            "PayLink: your payment of {Total} EGP to {Biller} was successful (bill {Amount} + fee {Fee}). Ref {Reference}.",
        [(NotificationEventTypes.PaymentCompleted, NotificationChannels.Push)] =
            "Payment successful: {Amount} EGP to {Biller}, fee {Fee} EGP, total {Total} EGP. Ref {Reference}.",
        [(NotificationEventTypes.PaymentCompleted, NotificationChannels.Email)] =
            "PayLink payment successful. Amount: {Amount} EGP; biller: {Biller}; fee: {Fee} EGP; total: {Total} EGP; reference: {Reference}.",

        [(NotificationEventTypes.PaymentFailed, NotificationChannels.Sms)] =
            "PayLink: your payment to {Biller} failed. Reason: {Reason} Your {Total} EGP is back in your wallet. Ref {Reference}.",
        [(NotificationEventTypes.PaymentFailed, NotificationChannels.Push)] =
            "Payment failed. Reason: {Reason} Your {Total} EGP is back in your wallet. Ref {Reference}.",
        [(NotificationEventTypes.PaymentFailed, NotificationChannels.Email)] =
            "Your PayLink payment to {Biller} failed. Reason: {Reason} The {Total} EGP hold was released to your wallet. Reference: {Reference}.",

        [(NotificationEventTypes.PaymentRejected, NotificationChannels.Sms)] =
            "PayLink: your payment to {Biller} was not accepted. Reason: {Reason} No money was taken. Ref {Reference}.",
        [(NotificationEventTypes.PaymentRejected, NotificationChannels.Push)] =
            "Payment not accepted. Reason: {Reason} No money was taken. Ref {Reference}.",
        [(NotificationEventTypes.PaymentRejected, NotificationChannels.Email)] =
            "Your PayLink payment to {Biller} was not accepted. Reason: {Reason} No money was taken. Reference: {Reference}.",

        // Unknown: push only, so the customer is not alarmed by an SMS and does not pay twice.
        [(NotificationEventTypes.PaymentProcessing, NotificationChannels.Push)] =
            "Your payment to {Biller} is still being processed. Your {Total} EGP is on hold; please do not pay again. Ref {Reference}."
    };

    private static readonly Dictionary<string, string> BillerNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ELECTROCO"] = "ElectroCo",
        ["AQUACO"] = "AquaCo",
        ["TOPUPNET"] = "TopUpNet",
        ["NETCO"] = "NetCo"
    };

    public string? EventTypeFor(PaymentState state) => state switch
    {
        PaymentState.Completed => NotificationEventTypes.PaymentCompleted,
        // The store moves Failed to Refunded in the same step, so both mean "failed, and the money is back".
        PaymentState.Failed or PaymentState.Refunded => NotificationEventTypes.PaymentFailed,
        PaymentState.Rejected => NotificationEventTypes.PaymentRejected,
        PaymentState.Unknown => NotificationEventTypes.PaymentProcessing,
        _ => null
    };

    public string? Render(string channel, PaymentStateChangedEvent e)
    {
        var eventType = EventTypeFor(e.State);
        if (eventType is null || !Templates.TryGetValue((eventType, channel), out var template))
            return null;

        var reason = string.IsNullOrWhiteSpace(e.Reason) ? "No reason was given." : e.Reason.Trim();
        if (!reason.EndsWith('.') && !reason.EndsWith('!') && !reason.EndsWith('?'))
            reason += ".";

        return template
            .Replace("{Biller}", BillerNames.GetValueOrDefault(e.BillerCode, e.BillerCode))
            .Replace("{Amount}", Money(e.Amount))
            .Replace("{Fee}", Money(e.Fee))
            .Replace("{Total}", Money(e.Total))
            .Replace("{Reference}", e.PaymentReference)
            .Replace("{Reason}", reason);
    }

    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
}
