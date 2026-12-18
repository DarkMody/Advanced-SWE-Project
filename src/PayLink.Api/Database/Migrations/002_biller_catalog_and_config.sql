-- Migration 002: Biller Catalog, Fee Rules, Promotions, Limits, and System Configuration

CREATE TABLE IF NOT EXISTS "Billers" (
    "Id" UUID PRIMARY KEY,
    "Code" VARCHAR(30) NOT NULL UNIQUE,
    "Name" VARCHAR(100) NOT NULL,
    "ProtocolType" VARCHAR(30) NOT NULL,
    "IsActive" BOOLEAN NOT NULL DEFAULT TRUE,
    "CreatedAtUtc" TIMESTAMPTZ(3) NOT NULL
);

CREATE TABLE IF NOT EXISTS "Services" (
    "Id" UUID PRIMARY KEY,
    "BillerId" UUID NOT NULL REFERENCES "Billers"("Id"),
    "Name" VARCHAR(100) NOT NULL,
    "ServiceType" VARCHAR(30) NOT NULL,
    "RequiredFieldsSchema" JSONB NOT NULL,
    "MinAmount" DECIMAL(18,2) NOT NULL,
    "MaxAmount" DECIMAL(18,2) NOT NULL,
    "IsActive" BOOLEAN NOT NULL DEFAULT TRUE,
    CONSTRAINT "CK_Services_AmountRange" CHECK ("MinAmount" > 0 AND "MaxAmount" >= "MinAmount")
);

CREATE INDEX IF NOT EXISTS "IX_Services_BillerId_IsActive"
    ON "Services" ("BillerId", "IsActive");

CREATE TABLE IF NOT EXISTS "FeeRules" (
    "Id" UUID PRIMARY KEY,
    "ServiceId" UUID NOT NULL REFERENCES "Services"("Id"),
    "CalculationType" VARCHAR(30) NOT NULL,
    "FixedAmount" DECIMAL(18,2) NULL,
    "PercentageRate" DECIMAL(5,4) NULL,
    "MinFeeAmount" DECIMAL(18,2) NULL,
    "TierThreshold" DECIMAL(18,2) NULL,
    "TierLowFee" DECIMAL(18,2) NULL,
    "TierHighFee" DECIMAL(18,2) NULL,
    "Version" INT NOT NULL DEFAULT 1,
    "EffectiveFromUtc" TIMESTAMPTZ(3) NOT NULL,
    "EffectiveToUtc" TIMESTAMPTZ(3) NULL,
    "UpdatedAtUtc" TIMESTAMPTZ(3) NOT NULL,
    CONSTRAINT "UQ_FeeRules_ServiceId_Version" UNIQUE ("ServiceId", "Version")
);

CREATE TABLE IF NOT EXISTS "Promotions" (
    "Id" UUID PRIMARY KEY,
    "BillerId" UUID NOT NULL REFERENCES "Billers"("Id"),
    "Name" VARCHAR(100) NOT NULL,
    "StartDateUtc" TIMESTAMPTZ(3) NOT NULL,
    "EndDateUtc" TIMESTAMPTZ(3) NOT NULL,
    "IsActive" BOOLEAN NOT NULL DEFAULT TRUE,
    CONSTRAINT "CK_Promotions_DateRange" CHECK ("EndDateUtc" >= "StartDateUtc")
);

CREATE TABLE IF NOT EXISTS "PaymentLimits" (
    "Id" UUID PRIMARY KEY,
    "VerificationLevel" VARCHAR(20) NOT NULL UNIQUE,
    "MinPaymentAmount" DECIMAL(18,2) NOT NULL,
    "MaxPaymentAmount" DECIMAL(18,2) NOT NULL,
    "DailyLimitAmount" DECIMAL(18,2) NOT NULL,
    "Version" INT NOT NULL DEFAULT 1,
    CONSTRAINT "CK_PaymentLimits_Range" CHECK ("MinPaymentAmount" > 0 AND "MaxPaymentAmount" >= "MinPaymentAmount" AND "DailyLimitAmount" >= "MinPaymentAmount")
);

CREATE TABLE IF NOT EXISTS "SystemConfigurations" (
    "ConfigKey" VARCHAR(80) PRIMARY KEY,
    "ConfigValue" VARCHAR(255) NOT NULL,
    "Description" VARCHAR(255) NOT NULL,
    "Version" INT NOT NULL DEFAULT 1,
    "UpdatedAtUtc" TIMESTAMPTZ(3) NOT NULL
);
