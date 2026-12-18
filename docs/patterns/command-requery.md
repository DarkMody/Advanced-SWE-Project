# Pattern note: Command (re-query of Unknown payments)

> Review note: this page records the implementation prompt, applied answer, critique, and source files. Team members should be able to explain and defend every decision in the live discussion.

## Problem

A payment that ends in Unknown (the biller did not answer in 10 s) must be asked about again after 1, 5 and 15 minutes, then wait for reconciliation. The re-query must survive a restart (the schedule is in the database), one failing payment must not stop the others, and the retry rules must be testable without waiting minutes.

## Code before

```csharp
// started when a payment becomes Unknown
_ = Task.Run(async () =>
{
    await Task.Delay(TimeSpan.FromMinutes(1));
    var r = await _billers.QueryAsync(payment.BillerCode, payment.Reference);
    if (r.Paid) { payment.Status = "Completed"; }
    else
    {
        await Task.Delay(TimeSpan.FromMinutes(5));
        // ... the same code again, then again for 15 minutes ...
    }
});
```

What is wrong: the schedule lives in memory (lost on restart); the retry logic is copied three times and mixed with state changes; an exception kills the task silently; the test would have to wait 21 minutes.

## AI refactoring prompt and answer

**Prompt used for the finalized design:**

> Act as a senior .NET engineer. Replace in-memory `Task.Delay` retry code for uncertain bill payments with the Command pattern. Each re-query must be an independently executable command created by a factory; the invoker must fetch only due payments and isolate one command's exception from the rest. Persist attempt count and next due time so a process restart does not lose the schedule. Apply final biller answers through the existing payment outcome handler/state transition path. Retry a non-final response after 1, 5 and 15 minutes. After the final non-final response, do not fail or refund the payment: an accepted biller request may have been processed, so preserve the hold and hand the payment to reconciliation. Provide clock-controlled tests that do not wait in real time.

**Answer applied:**

`RequeryPaymentCommand` is the command; `RequeryCommandFactory` constructs it; `RequeryRunner` is the invoker. `RetryPolicy` computes the schedule. `IUnknownPaymentStore` persists `QueryAttempts`/`NextQueryAtUtc`, and `IPaymentOutcomeHandler` applies confirmed/refused outcomes through the payment state machine. A still-`SentToBiller` asynchronous payment is moved to `Unknown` when all three queries return non-final answers, so it can be picked up by reconciliation without releasing the hold.

## Critique of the answer

- **Kept:** persisted next-query timestamps survive worker/API restarts; commands are processed independently so one biller failure does not stop the rest of the batch.
- **Kept:** confirmed/refused results go through the shared outcome handler and atomic state transition rather than setting a status directly.
- **Rejected:** treating `Pending` as `Failed` or releasing the hold after the last query. The biller may have accepted the payment even though its callback is late or missing.
- **Fixed:** callback-waiting payments are also polled. If all three status requests remain non-final, the store moves a still-`SentToBiller` payment to `Unknown` and clears its next-query time; reconciliation owns the next decision.
- **Verification:** `RequeryTests.TopUpNetPendingAfterAllThreeRequeries_BecomesUnknownAndKeepsTheReconciliationPath` now covers the three non-final TopUpNet responses without real delays.

## Final code

| Role | File |
|---|---|
| Command (one re-query as an object) | `Requery/RequeryPaymentCommand.cs` (`IRequeryCommand`, `RequeryPaymentCommand`) |
| Command creation | `RequeryCommandFactory` (same file) |
| Invoker (runs the due commands) | `Requery/RequeryRunner.cs`, `RequeryBackgroundService` |
| Receivers | `IBillerGateway` (asks the biller), `IPaymentOutcomeHandler` (applies the answer), `IUnknownPaymentStore` (schedule) |
| Retry rules | `Requery/RetryPolicy.cs` (1, 5, 15 minutes; `Requery:DelaysMinutes`) |
| Tests | `RetryPolicyTests`, `RequeryTests` (a clock the test moves by hand: no waiting) |
