-- Migration 006: Customer Refund Requests (FR-27)

CREATE TABLE IF NOT EXISTS "RefundRequests" (
    "Id" UUID PRIMARY KEY,
    "PaymentId" UUID NOT NULL REFERENCES "Payments"("Id"),
    "PaymentReference" VARCHAR(40) NOT NULL,
    "CustomerAccountId" UUID NOT NULL REFERENCES "Accounts"("Id"),
    "RequestedByUserId" UUID NULL REFERENCES "Users"("Id"),
    "Reason" VARCHAR(500) NOT NULL,
    "Status" VARCHAR(20) NOT NULL,
    "CreatedAtUtc" TIMESTAMPTZ(3) NOT NULL,
    "ResolvedAtUtc" TIMESTAMPTZ(3) NULL,
    "ResolvedByUserId" UUID NULL REFERENCES "Users"("Id"),
    "ResolutionNote" VARCHAR(500) NULL
);

CREATE INDEX IF NOT EXISTS "IX_RefundRequests_Status_CreatedAtUtc"
    ON "RefundRequests" ("Status", "CreatedAtUtc" DESC);

CREATE UNIQUE INDEX IF NOT EXISTS "UQ_RefundRequests_PaymentId_Pending"
    ON "RefundRequests" ("PaymentId")
    WHERE "Status" = 'Pending';

