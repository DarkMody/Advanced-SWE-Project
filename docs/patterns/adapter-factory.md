# Pattern note: Adapter + Factory (Biller Integration)

> Review note: this page records the implementation prompt, applied answer, critique, and source files. Team members should be able to explain and defend every decision in the live discussion.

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

**Prompt used for the finalized design:**

> Act as a senior .NET backend architect. Refactor PayLink biller calls so Payment Processing depends only on `IBillerGateway` and a biller-neutral request/result contract. Implement one `IBillerAdapter` for ElectroCo REST/JSON, AquaCo SOAP-style XML, and TopUpNet asynchronous REST/JSON. Hide protocol serialization, field names, callback details and response codes inside each adapter. Discover adapters through dependency injection rather than a hard-coded biller switch. Keep timeout and exception-to-outcome handling in one gateway. A timeout or an ambiguous response must be `Unknown` (money remains held); only a connection failure that proves the request was not sent may be `NotReached`. Keep ElectroCo v2 changes inside its integration folder/configuration and add tests for success, refusal, timeout and unknown outcomes.

**Answer applied:**

`IBillerAdapter` gives each integration the same inquiry/pay/query surface. `BillerAdapterFactory` builds a case-insensitive dictionary from DI-registered adapters and rejects duplicate biller codes. `BillerGateway` applies each biller's configured timeout once and maps timeout/unexpected payment errors to `Unknown`; connection failures that occur before the request reaches the biller become `NotReached`. Adapter implementations own their REST/JSON, SOAP/XML, or asynchronous callback contracts.

## Critique of the answer

- **Kept:** protocol-specific parsing and field names are isolated in the adapters; `BillerAdapterFactory` discovers adapters from DI and fails at startup on duplicate biller codes.
- **Kept:** timeout handling is centralized in `BillerGateway`, so a new adapter cannot silently forget it.
- **Rejected:** treating every HTTP exception as a definite failure. Once the request may have reached a biller, the outcome is ambiguous and must stay `Unknown` to protect the held funds.
- **Limitation:** adding an adapter class is not by itself sufficient; it must be picked up by assembly scanning and have a matching `Billers:CODE` configuration section. ElectroCo v2 is deliberately implemented only inside its adapter and configuration.
- **Verification:** `BillerGatewayTests`, `FactoryTests`, and the adapter-specific test classes cover the shared outcome contract; the end-to-end stack still needs to be run with Docker before submission.

## Final code

| Role | File |
|---|---|
| Target interface (Adapter) | `src/PayLink.Api/BillerIntegration/Contracts/IBillerAdapter.cs` |
| Adapters | `Adapters/ElectroCo/ElectroCoAdapter.cs`, `Adapters/AquaCo/AquaCoAdapter.cs`, `Adapters/TopUpNet/TopUpNetAdapter.cs` |
| Factory | `Gateway/BillerAdapterFactory.cs` (adapters are found by the DI container: `BillerIntegrationModule.cs`) |
| Cross-cutting rules (timeout, failure -> outcome) | `Gateway/BillerGateway.cs` |
| Tests | `BillerGatewayTests`, `FactoryTests`, `ElectroCoAdapterTests`, `AquaCoAdapterTests`, `TopUpNetAdapterTests` |

Result: a new biller is a new folder under `Adapters/` plus a configuration section (hard case #8); ElectroCo v2 changed only `Adapters/ElectroCo/` and configuration.
