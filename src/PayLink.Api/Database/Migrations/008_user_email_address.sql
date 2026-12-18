-- Optional customer email address for the Email notification channel.
ALTER TABLE "Users"
    ADD COLUMN IF NOT EXISTS "EmailAddress" VARCHAR(254) NULL;
