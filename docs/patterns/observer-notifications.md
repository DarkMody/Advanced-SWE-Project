# Observer: notifications (Member 4)

**Folder:** `src/PayLink.Api/Modules/Notifications/`
**Tests:** `tests/PayLink.Tests/Notifications/` (including hard case #5)
**Decision record:** `docs/architecture/ADR-004-notifications-over-redis-streams.md`

## Problem
When a payment changes state, several independent things must happen (SMS, push, and optional email) without the payment code knowing about any of them, and one of them failing must not stop the others or the payment.

## Code before
There was no notification code, only the `Notifications` tables and a read model for support. A direct call `smsProvider.Send(...)` from the payment service would have tied payment latency and success to the SMS provider.

## AI refactoring / design prompt and answer
**Prompt:**
> Act as a backend architect. Design and implement `src/PayLink.Api/Modules/Notifications/` for PayLink payment state changes (`Completed`, `Failed`, `Refunded`).
> Context: FR-22/23, US-49..53, and ADR-004 (Redis Streams as the broker between `api` in `Publisher` mode and `notifications-worker` in `Consumer` mode).
> Constraints: payment completion/latency must never depend on SMS/Push availability; at-least-once delivery with idempotency; no PII (phone numbers/tokens) placed on the Redis stream; retry failed deliveries 3 times with backoff, then mark `Undelivered` with no cross-channel fallback. Provide pure unit tests, retry tests, event bus tests, and Hard Case #5.

**Answer:**
Implemented `IPaymentEventSubject` (`PaymentEventSubject`) and `IPaymentEventObserver` (`ChannelNotificationObserver` for `SmsChannel`, `PushChannel`, and `EmailChannel`), `NotificationDelivery.Decide` as a pure retry/state-transition function (one initial attempt plus up to 3 retries (4 attempts total), then `Undelivered`), `NotificationWorker` (Redis Streams consumer group `notifications` + retry sweeper), `RedisEventBus` / `InMemoryEventBus`, and migrations `007_notification_delivery.sql` and `008_user_email_address.sql`.

## Critique of the answer
- Kept: the subject runs every observer even if one throws, and then throws an `AggregateException` so the broker redelivers; observers are idempotent (unique index), so redelivery is safe.
- Rejected: observers called inside the payment database transaction (a provider outage would hold locks).
- Rejected: sending the phone number in the event (personal data on the broker); the consumer looks it up.
- Rejected: falling back to another channel when one is Undelivered (US-52 says no fallback).
- Decision: a failed payment sends **one** message ("failed, money is back") instead of the two of US-50 (failed, then refunded), because the store moves Failed to Refunded in one step. The new balance is not in the message. Record this in the ambiguity list.
- Known limit: if Redis is down at the moment of a payment, that event is lost (outbox = next step, ADR-004).
- Not verified here: compile and test run.

## Final code
Subject `PaymentEventSubject`; observers `ChannelNotificationObserver` (SMS, Push, Email); channels `SmsChannel`, `PushChannel`, `EmailChannel` over mock providers; `NotificationDelivery.Decide` (the whole retry rule as a pure function); `NotificationWorker` (consumer + sweeper); `RedisEventBus` / `InMemoryEventBus`; migrations `007_notification_delivery.sql` and `008_user_email_address.sql`.


## Completed channel and worker-recovery follow-up

- User registration accepts an optional email address, normalizes and validates it, and persists it in migration `008_user_email_address.sql`. Customers without an email are not given an undeliverable Email row; they continue to receive SMS and Push.
- `EmailChannel` uses `IEmailProvider`; `MockEmailProvider` records accepted messages for tests. Completion, failure, and rejection templates support Email. Unknown remains Push-only to avoid a customer treating an unresolved payment as final.
- `RedisEventBus` uses `XAUTOCLAIM` to recover entries pending under a previous consumer name and persists handler-failure counters in Redis with a TTL. Repeated poison messages go to the `.dead` stream with source metadata.
- The broker still has no transactional outbox: a Redis outage at the instant the API publishes a payment-state event can lose that event. That limitation remains explicit; adding an outbox is outside this implementation.
