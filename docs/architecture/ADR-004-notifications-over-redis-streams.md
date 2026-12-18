# ADR-004: Notifications are event-driven, over Redis Streams

- **Status:** accepted (Member 4)
- **Date:** 2026-12-17
- **Context in the brief:** section 3.4 asks to evolve at least Notifications through a message broker or event bus, running in docker compose.

## Problem

Notifications were meant to be a part of the payment flow: when a payment completes or fails, the customer gets an SMS and a push message (FR-22). A slow or broken SMS provider must never slow down, fail or undo a payment (hard case 5, US-51), and a failed message must be retried 3 times and then marked undelivered (FR-23).

## Options

| Option | For | Against |
|---|---|---|
| A. Call the SMS/push providers inside the payment request | Simplest | The customer waits for the provider; an outage breaks or slows payments. Rejected. |
| B. In-process queue (`Channel<T>`) in the same container | No extra service | Messages are lost when the container restarts; cannot be split into its own service; nothing to show for "broker in docker compose". Kept only as the test and local fallback (`InMemoryEventBus`). |
| C. Redis Pub/Sub | Very simple | A message is lost if the consumer is down for a moment. Rejected. |
| **D. Redis Streams with a consumer group** | Messages are stored until acknowledged; a crashed consumer re-reads its unacknowledged messages; one small container; the team's chosen broker; the .NET client is mature | At-least-once delivery, so the consumer must be idempotent; fewer features than Kafka (no partitions by key, simpler retention). |
| E. RabbitMQ or Kafka | Richer routing / very high throughput | More to run and learn; the load (100 payments/s) does not need it. |
| F. Transactional outbox in PostgreSQL + relay to the broker | No event is lost when Redis is down at the moment of the payment | More code (an outbox table and a relay). Listed as the next step, see consequences. |

## Decision

Option D.

- `PaymentProcessingService` and `PaymentOutcomeHandler` call `IPaymentEventPublisher` after a state change that really happened (`MoveAsync` returned `Applied`). The publisher puts a `PaymentStateChangedEvent` on the stream `paylink.payment-events` and **never throws**.
- A separate container, `notifications-worker` (same image, `Notifications__Mode=Consumer`), reads the stream in the consumer group `notifications`, acknowledges a message when it was handled, and runs the retry sweeper.
- The API runs as `Notifications__Mode=Publisher`. Without Redis configured the same code runs in `Embedded` mode with the in-memory bus (local runs, unit tests).
- The event carries ids, amounts and the reason, **no phone number**. The consumer looks the customer up in its own database tables.
- Idempotency: unique index on `Notifications (PaymentId, EventType, Channel)` (migration 007). A message delivered twice, or a duplicate TopUpNet callback, creates no second notification.
- A message whose handler keeps failing (5 times) is moved to `paylink.payment-events.dead` so that the stream keeps moving.

## Who owns which data

The Notifications module owns the `Notifications` and `NotificationAttempts` tables. Other modules read them only through the support search (FR-20) and `GET /api/admin/notifications/payments/{id}`. It reads accounts and system configuration through `IPayLinkStore`, read only.

## Consequences

- **Performance:** the payment request only does one `XADD` (about a millisecond); delivery time no longer counts in payment latency.
- **Availability:** with the SMS provider down or the worker stopped, payments continue. If Redis is down, payments continue too, but the events of that period are not sent (logged as warnings). The outbox (option F) closes this gap; it is the known limit of this decision.
- **Modifiability:** a new channel (email) is one `INotificationChannel` class, one `AddNotificationChannel<T>()` call and its templates. A new notification event is one template entry.
- **Operations:** one more container (Redis, with append-only persistence on a volume). Health: `redis-cli ping`; backlog: `XINFO GROUPS paylink.payment-events` (`lag`).
- **Reconciliation** (Member 3) can use the same bus later without changing the broker choice.
