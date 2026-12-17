# Pattern note: Adapter + Factory (Biller Integration)

> Your part: the AI prompt, the AI answer and your critique must be **yours** (the brief asks for them in your own words and for the prompt log). Everything marked TODO is for you to fill in.

## Problem

Payment Processing has to pay three billers that speak three different protocols (ElectroCo JSON, AquaCo SOAP XML, TopUpNet async JSON), and a fourth will come (hard case #8), and ElectroCo will change its API (v2). If Payment Processing knows about any of this, every new biller or API change touches the core.

## Code before

```csharp
// in PaymentService: one method that knows every biller
if (payment.BillerCode == "ELECTROCO")
{
    var json = JsonSerializer.Serialize(new { reference = payment.Reference, meterNumber = payment.Fields["meter_number"], amount = payment.Amount });
    var response = await _http.PostAsync("http://electroco/api/v1/payments", new StringContent(json));
    var body = await response.Content.ReadAsStringAsync();
    return body.Contains("PAID") ? Result.Paid : Result.Failed;
}
else if (payment.BillerCode == "AQUACO")
{
    var xml = $"<Envelope>...<SubscriberNo>{payment.Fields["subscriber_number"]}</SubscriberNo>...</Envelope>";
    // ... a different URL, different parsing, different error codes
}
else if (payment.BillerCode == "TOPUPNET") { /* ... callback, accepted/pending ... */ }
```

What is wrong: protocol details, URLs, error codes and unit conversions live in the core; a new biller edits `PaymentService`; a timeout or an HTTP error is handled (or forgotten) three times; the core cannot be tested without HTTP.

## AI refactoring prompt and answer

TODO (you): the exact prompt you gave, and the AI's answer.

## Your critique of the answer

TODO (you). Things worth checking in an AI answer for this refactoring, from this design:
- Did it put the timeout and the exception handling inside every adapter (repeated, easy to forget), or once in a gateway?
- Did it make the factory a `switch` on the biller code (a new biller edits the factory) or discover adapters through the DI container?
- Did the adapter's return type leak protocol details (HTTP status, XML) to the caller?
- Does an unexpected exception end the payment as Failed (money could be lost) or as Unknown (held, re-queried)?

## Final code

| Role | File |
|---|---|
| Target interface (Adapter) | `src/PayLink.Api/BillerIntegration/Contracts/IBillerAdapter.cs` |
| Adapters | `Adapters/ElectroCo/ElectroCoAdapter.cs`, `Adapters/AquaCo/AquaCoAdapter.cs`, `Adapters/TopUpNet/TopUpNetAdapter.cs` |
| Factory | `Gateway/BillerAdapterFactory.cs` (adapters are found by the DI container: `BillerIntegrationModule.cs`) |
| Cross-cutting rules (timeout, failure -> outcome) | `Gateway/BillerGateway.cs` |
| Tests | `BillerGatewayTests`, `FactoryTests`, `ElectroCoAdapterTests`, `AquaCoAdapterTests`, `TopUpNetAdapterTests` |

Result: a new biller is a new folder under `Adapters/` plus a configuration section (hard case #8); ElectroCo v2 changed only `Adapters/ElectroCo/` and configuration.
