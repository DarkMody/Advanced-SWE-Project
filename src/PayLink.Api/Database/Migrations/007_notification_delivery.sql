-- Migration 007: notification delivery (Member 4).
-- One notification per payment, event type and channel: a message that arrives twice from the broker
-- (at-least-once delivery) or a duplicate biller callback never sends a second SMS or push.
-- PaymentId is nullable and NULLs are distinct in a unique index, so notifications without a payment are not affected.
CREATE UNIQUE INDEX IF NOT EXISTS "UX_Notifications_Payment_Event_Channel"
    ON "Notifications" ("PaymentId", "EventType", "Channel");

-- The retry worker looks for Pending notifications whose retry time has come.
CREATE INDEX IF NOT EXISTS "IX_Notifications_Pending_NextRetry"
    ON "Notifications" ("NextRetryAtUtc") WHERE "Status" = 'Pending';

CREATE INDEX IF NOT EXISTS "IX_NotificationAttempts_NotificationId"
    ON "NotificationAttempts" ("NotificationId", "AttemptNumber");

