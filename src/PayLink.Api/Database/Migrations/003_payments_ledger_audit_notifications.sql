-- Migration 003: Payments, Ledger, Audit Log, Idempotency, and Notifications

CREATE TABLE IF NOT EXISTS "Payments" (
    "Id" UUID PRIMARY KEY,
    "PaymentReference" VARCHAR(40) NOT NULL UNIQUE,
    "BillerReference" VARCHAR(80) NULL,
    "CustomerAccountId" UUID NOT NULL REFERENCES "Accounts"("Id"),
    "InitiatingAgentAccountId" UUID NULL REFERENCES "Accounts"("Id"),
    "ServiceId" UUID NOT NULL REFERENCES "Services"("Id"),
    "CustomerIdentifierMasked" VARCHAR(64) NOT NULL,
    "CustomerInputEncrypted" TEXT NOT NULL,
    "PrincipalAmount" DECIMAL(18,2) NOT NULL,
    "FeeAmount" DECIMAL(18,2) NOT NULL,
    "TotalAmount" DECIMAL(18,2) NOT NULL,
    "AgentCommissionAmount" DECIMAL(18,2) NOT NULL DEFAULT 0.00,
    "State" VARCHAR(20) NOT NULL,
    "FailureReason" VARCHAR(255) NULL,
    "IsReconciliationFlagged" BOOLEAN NOT NULL DEFAULT FALSE,
    "ReconciliationNote" VARCHAR(255) NULL,
    "CreatedAtUtc" TIMESTAMPTZ(3) NOT NULL,
    "UpdatedAtUtc" TIMESTAMPTZ(3) NOT NULL
);

CREATE INDEX IF NOT EXISTS "IX_Payments_BillerReference"
    ON "Payments" ("BillerReference") WHERE "BillerReference" IS NOT NULL;

CREATE INDEX IF NOT EXISTS "IX_Payments_CustomerAccountId_CreatedAtUtc"
    ON "Payments" ("CustomerAccountId", "CreatedAtUtc" DESC);

CREATE TABLE IF NOT EXISTS "LedgerEntries" (
    "Id" UUID PRIMARY KEY,
    "WalletId" UUID NOT NULL REFERENCES "Wallets"("Id"),
    "PaymentId" UUID NULL REFERENCES "Payments"("Id"),
    "InitiatingAgentUserId" UUID NULL REFERENCES "Users"("Id"),
    "EntryType" VARCHAR(30) NOT NULL,
    "AvailableDelta" DECIMAL(18,2) NOT NULL,
    "HeldDelta" DECIMAL(18,2) NOT NULL,
    "CreatedAtUtc" TIMESTAMPTZ(3) NOT NULL
);

CREATE INDEX IF NOT EXISTS "IX_LedgerEntries_WalletId_CreatedAtUtc"
    ON "LedgerEntries" ("WalletId", "CreatedAtUtc" DESC);

CREATE INDEX IF NOT EXISTS "IX_LedgerEntries_PaymentId"
    ON "LedgerEntries" ("PaymentId") WHERE "PaymentId" IS NOT NULL;

CREATE TABLE IF NOT EXISTS "AuditRecords" (
    "Id" UUID PRIMARY KEY,
    "LedgerEntryId" UUID NULL UNIQUE REFERENCES "LedgerEntries"("Id"),
    "ActorUserId" UUID NULL REFERENCES "Users"("Id"),
    "ActorType" VARCHAR(20) NOT NULL,
    "Action" VARCHAR(60) NOT NULL,
    "EntityType" VARCHAR(50) NOT NULL,
    "EntityId" VARCHAR(64) NOT NULL,
    "OldValueJson" TEXT NULL,
    "NewValueJson" TEXT NULL,
    "Reason" VARCHAR(500) NOT NULL,
    "OccurredAtUtc" TIMESTAMPTZ(3) NOT NULL
);

CREATE INDEX IF NOT EXISTS "IX_AuditRecords_Entity_Action_OccurredAtUtc"
    ON "AuditRecords" ("EntityType", "EntityId", "Action", "OccurredAtUtc" DESC);

CREATE INDEX IF NOT EXISTS "IX_AuditRecords_ActorUserId_OccurredAtUtc"
    ON "AuditRecords" ("ActorUserId", "OccurredAtUtc" DESC);

CREATE TABLE IF NOT EXISTS "PaymentStateTransitions" (
    "Id" UUID PRIMARY KEY,
    "PaymentId" UUID NOT NULL REFERENCES "Payments"("Id"),
    "FromState" VARCHAR(20) NULL,
    "ToState" VARCHAR(20) NOT NULL,
    "Reason" VARCHAR(255) NOT NULL,
    "TransitionedAtUtc" TIMESTAMPTZ(3) NOT NULL
);

CREATE INDEX IF NOT EXISTS "IX_PaymentStateTransitions_PaymentId"
    ON "PaymentStateTransitions" ("PaymentId", "TransitionedAtUtc");

CREATE TABLE IF NOT EXISTS "PaymentSubmissionAttempts" (
    "Id" UUID PRIMARY KEY,
    "CustomerAccountId" UUID NOT NULL REFERENCES "Accounts"("Id"),
    "InitiatingAgentAccountId" UUID NULL REFERENCES "Accounts"("Id"),
    "IdempotencyKey" VARCHAR(100) NOT NULL,
    "PaymentId" UUID NULL UNIQUE REFERENCES "Payments"("Id"),
    "WasRejected" BOOLEAN NOT NULL,
    "RejectionReason" VARCHAR(255) NULL,
    "SubmittedAtUtc" TIMESTAMPTZ(3) NOT NULL
);

CREATE INDEX IF NOT EXISTS "IX_PaymentSubmissionAttempts_Customer_SubmittedAtUtc"
    ON "PaymentSubmissionAttempts" ("CustomerAccountId", "SubmittedAtUtc" DESC);

CREATE TABLE IF NOT EXISTS "PaymentAttempts" (
    "Id" UUID PRIMARY KEY,
    "PaymentId" UUID NOT NULL REFERENCES "Payments"("Id"),
    "AttemptNumber" INT NOT NULL,
    "AttemptType" VARCHAR(20) NOT NULL,
    "RequestPayload" TEXT NULL,
    "ResponsePayload" TEXT NULL,
    "Outcome" VARCHAR(30) NOT NULL,
    "IsDuplicateCallback" BOOLEAN NOT NULL DEFAULT FALSE,
    "AttemptedAtUtc" TIMESTAMPTZ(3) NOT NULL
);

CREATE INDEX IF NOT EXISTS "IX_PaymentAttempts_PaymentId"
    ON "PaymentAttempts" ("PaymentId", "AttemptedAtUtc");

CREATE TABLE IF NOT EXISTS "IdempotencyRecords" (
    "Id" UUID PRIMARY KEY,
    "CustomerAccountId" UUID NOT NULL REFERENCES "Accounts"("Id"),
    "IdempotencyKey" VARCHAR(100) NOT NULL,
    "RequestHash" VARCHAR(64) NOT NULL,
    "PaymentId" UUID NULL UNIQUE REFERENCES "Payments"("Id"),
    "ResponseSnapshot" TEXT NULL,
    "CreatedAtUtc" TIMESTAMPTZ(3) NOT NULL,
    CONSTRAINT "UQ_IdempotencyRecords_Customer_Key" UNIQUE ("CustomerAccountId", "IdempotencyKey")
);

CREATE TABLE IF NOT EXISTS "Notifications" (
    "Id" UUID PRIMARY KEY,
    "UserId" UUID NOT NULL REFERENCES "Users"("Id"),
    "PaymentId" UUID NULL REFERENCES "Payments"("Id"),
    "Channel" VARCHAR(15) NOT NULL,
    "EventType" VARCHAR(40) NOT NULL,
    "RenderedBody" TEXT NOT NULL,
    "Status" VARCHAR(20) NOT NULL,
    "AttemptCount" INT NOT NULL DEFAULT 0,
    "NextRetryAtUtc" TIMESTAMPTZ(3) NULL,
    "CreatedAtUtc" TIMESTAMPTZ(3) NOT NULL
);

CREATE INDEX IF NOT EXISTS "IX_Notifications_PaymentId"
    ON "Notifications" ("PaymentId") WHERE "PaymentId" IS NOT NULL;

CREATE TABLE IF NOT EXISTS "NotificationAttempts" (
    "Id" UUID PRIMARY KEY,
    "NotificationId" UUID NOT NULL REFERENCES "Notifications"("Id"),
    "AttemptNumber" INT NOT NULL,
    "IsSuccess" BOOLEAN NOT NULL,
    "IsPermanentError" BOOLEAN NOT NULL,
    "ErrorMessage" VARCHAR(255) NULL,
    "AttemptedAtUtc" TIMESTAMPTZ(3) NOT NULL
);

-- Enforce append-only immutability on LedgerEntries and AuditRecords (FR-5 US-08, FR-25 US-61)
CREATE OR REPLACE FUNCTION paylink_prevent_mutation()
RETURNS TRIGGER AS $$
BEGIN
    RAISE EXCEPTION 'Table % is append-only; UPDATE and DELETE operations are prohibited.', TG_TABLE_NAME;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS "TR_LedgerEntries_Immutable" ON "LedgerEntries";
CREATE TRIGGER "TR_LedgerEntries_Immutable"
    BEFORE UPDATE OR DELETE ON "LedgerEntries"
    FOR EACH ROW EXECUTE FUNCTION paylink_prevent_mutation();

DROP TRIGGER IF EXISTS "TR_AuditRecords_Immutable" ON "AuditRecords";
CREATE TRIGGER "TR_AuditRecords_Immutable"
    BEFORE UPDATE OR DELETE ON "AuditRecords"
    FOR EACH ROW EXECUTE FUNCTION paylink_prevent_mutation();
