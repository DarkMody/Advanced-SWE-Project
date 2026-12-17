# Observer: notifications (Member 4)

**Folder:** `src/PayLink.Api/Modules/Notifications/`
**Tests:** `tests/PayLink.Tests/Notifications/` (including hard case #5)
**Decision record:** `docs/architecture/ADR-004-notifications-over-redis-streams.md`

## Problem
When a payment changes state, several independent things must happen (SMS, push, later email) without the payment code knowing about any of them, and one of them failing must not stop the others or the payment.

## Code before
There was no notification code, only the `Notifications` tables and a read model for support. A direct call `smsProvider.Send(...)` from the payment service would have tied payment latency and success to the SMS provider.

## AI refactoring / design prompt and answer
*(Fill with your real prompt.)* Draft: role = backend architect; context = payment states of section 2.5, FR-22/23, US-49..53, Redis as the broker; constraints = payments never fail because of notifications, at-least-once delivery, no personal data on the broker, retry 3 times then Undelivered; output = classes, SQL, tests.
Answer: `IPaymentEventSubject` / `IPaymentEventObserver`, one `ChannelNotificationObserver` per channel, `NotificationDelivery` for send and retry, Redis Streams worker.

## Critique of the answer
- Kept: the subject runs every observer even if one throws, and then throws an `AggregateException` so the broker redelivers; observers are idempotent (unique index), so redelivery is safe.
- Rejected: observers called inside the payment database transaction (a provider outage would hold locks).
- Rejected: sending the phone number in the event (personal data on the broker); the consumer looks it up.
- Rejected: falling back to another channel when one is Undelivered (US-52 says no fallback).
- Decision: a failed payment sends **one** message ("failed, money is back") instead of the two of US-50 (failed, then refunded), because the store moves Failed to Refunded in one step. The new balance is not in the message. Record this in the ambiguity list.
- Known limit: if Redis is down at the moment of a payment, that event is lost (outbox = next step, ADR-004).
- Not verified here: compile and test run.

## Final code
Subject `PaymentEventSubject`; observers `ChannelNotificationObserver` (SMS, Push); channels `SmsChannel`, `PushChannel` over mock providers; `NotificationDelivery.Decide` (the whole retry rule as a pure function); `NotificationWorker` (consumer + sweeper); `RedisEventBus` / `InMemoryEventBus`; migration `006_notification_delivery.sql`.
