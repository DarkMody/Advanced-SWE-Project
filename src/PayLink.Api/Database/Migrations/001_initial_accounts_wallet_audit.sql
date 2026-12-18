-- Migration 001: Identity, Accounts, Wallets, and Account Blocks

CREATE TABLE IF NOT EXISTS "Users" (
    "Id" UUID PRIMARY KEY,
    "Role" VARCHAR(20) NOT NULL,
    "FullName" VARCHAR(150) NOT NULL,
    "PhoneNumber" VARCHAR(20) NOT NULL UNIQUE,
    "PasswordHash" VARCHAR(255) NOT NULL,
    "TerminalCode" VARCHAR(50) NULL UNIQUE,
    "IsActive" BOOLEAN NOT NULL DEFAULT TRUE,
    "CreatedAtUtc" TIMESTAMPTZ(3) NOT NULL
);

CREATE TABLE IF NOT EXISTS "Accounts" (
    "Id" UUID PRIMARY KEY,
    "UserId" UUID NOT NULL UNIQUE REFERENCES "Users"("Id"),
    "Status" VARCHAR(20) NOT NULL,
    "VerificationLevel" VARCHAR(20) NOT NULL,
    "CreatedAtUtc" TIMESTAMPTZ(3) NOT NULL,
    "UpdatedAtUtc" TIMESTAMPTZ(3) NOT NULL
);

CREATE TABLE IF NOT EXISTS "Wallets" (
    "Id" UUID PRIMARY KEY,
    "AccountId" UUID NOT NULL UNIQUE REFERENCES "Accounts"("Id"),
    "Currency" CHAR(3) NOT NULL DEFAULT 'EGP',
    "CreatedAtUtc" TIMESTAMPTZ(3) NOT NULL
);

CREATE TABLE IF NOT EXISTS "AccountBlocks" (
    "Id" UUID PRIMARY KEY,
    "AccountId" UUID NOT NULL REFERENCES "Accounts"("Id"),
    "BlockType" VARCHAR(20) NOT NULL,
    "Reason" VARCHAR(255) NOT NULL,
    "BlockedByUserId" UUID NULL REFERENCES "Users"("Id"),
    "BlockedAtUtc" TIMESTAMPTZ(3) NOT NULL,
    "ExpiresAtUtc" TIMESTAMPTZ(3) NULL,
    "UnblockedAtUtc" TIMESTAMPTZ(3) NULL,
    "UnblockedByUserId" UUID NULL REFERENCES "Users"("Id")
);

CREATE INDEX IF NOT EXISTS "IX_AccountBlocks_AccountId_Active"
    ON "AccountBlocks" ("AccountId", "UnblockedAtUtc", "ExpiresAtUtc");
