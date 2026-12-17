# Pattern note: Command (re-query of Unknown payments)

> Your part: the AI prompt, the AI answer and your critique must be **yours**. Everything marked TODO is for you to fill in.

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

TODO (you).

## Your critique of the answer

TODO (you). Things worth checking:
- Is the schedule stored (`payments.query_attempts`, `payments.next_query_at`) or only in memory?
- Does it apply a late answer through the payment's state machine (atomic, idempotent), or write `payment.Status` directly (a second callback could double-complete it)?
- Does one failing re-query stop the others?
- After the last attempt, does it mark the payment Failed (wrong: the biller may have it) or leave it Unknown for reconciliation?

## Final code

| Role | File |
|---|---|
| Command (one re-query as an object) | `Requery/RequeryPaymentCommand.cs` (`IRequeryCommand`, `RequeryPaymentCommand`) |
| Command creation | `RequeryCommandFactory` (same file) |
| Invoker (runs the due commands) | `Requery/RequeryRunner.cs`, `RequeryBackgroundService` |
| Receivers | `IBillerGateway` (asks the biller), `IPaymentOutcomeHandler` (applies the answer), `IUnknownPaymentStore` (schedule) |
| Retry rules | `Requery/RetryPolicy.cs` (1, 5, 15 minutes; `Requery:DelaysMinutes`) |
| Tests | `RetryPolicyTests`, `RequeryTests` (a clock the test moves by hand: no waiting) |
