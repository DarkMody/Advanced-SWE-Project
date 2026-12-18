-- Re-query schedule of Unknown/pending payments, stored reconciliation reports, and the field names the adapters use.
ALTER TABLE "Payments" ADD COLUMN IF NOT EXISTS "QueryAttempts" INT NOT NULL DEFAULT 0;
ALTER TABLE "Payments" ADD COLUMN IF NOT EXISTS "NextQueryAtUtc" TIMESTAMPTZ(3) NULL;
CREATE INDEX IF NOT EXISTS "IX_Payments_NextQueryAtUtc" ON "Payments" ("NextQueryAtUtc") WHERE "NextQueryAtUtc" IS NOT NULL;

CREATE TABLE IF NOT EXISTS "ReconciliationReports" (
    "ReportDate" DATE PRIMARY KEY,
    "ReportJson" JSONB NOT NULL
);

-- For databases already seeded with the old camelCase names.
UPDATE "Services" SET "RequiredFieldsSchema" = replace(replace(replace("RequiredFieldsSchema"::text,
    '"meterNumber"', '"meter_number"'), '"subscriptionNumber"', '"subscriber_number"'), '"phoneNumber"', '"phone_number"')::jsonb;
