# PayLink

Bill-payment and digital wallet backend (C# / .NET + PostgreSQL).

## Quick Start (2 Commands)

```bash
cp .env.example .env
docker compose up --build
```

Verify the stack is running:
- **Liveness:** `curl http://localhost:8080/health`
- **Database readiness:** `curl http://localhost:8080/health/db`
- **OpenAPI / Swagger UI:** `http://localhost:8080/swagger`
- **OpenAPI JSON spec:** `http://localhost:8080/swagger/v1/swagger.json`

## Local Development & Tests

```bash
dotnet restore
dotnet build --configuration Release --no-restore
dotnet test --configuration Release --no-build --verbosity normal
```

> Note: If running on a machine with only the .NET 8 SDK installed, pass `-p:PayLinkTargetFramework=net8.0` to `dotnet restore/build/test`. The default target framework remains `net10.0` for CI and Docker.

## Seeded Demo Data

Database migrations (`src/PayLink.Api/Database/Migrations/001..005`) run automatically on startup against PostgreSQL (and are mirrored in `InMemoryPayLinkStore` when no DB connection string is configured):

- **Billers:** `ELECTROCO` (REST/JSON), `AQUACO` (SOAP/XML), `TOPUPNET` (Async Callback), `NETCO` (Batch CSV)
- **Demo Users (use `X-User-Id` / `X-User-Role` headers):**
  - Admin: `aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1` (`X-User-Role: Admin`)
  - Support: `aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa2` (`X-User-Role: Support`)
  - Agent (`TERM-001`, Account `bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb3`): `aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa3` (`X-User-Role: Agent`)
  - Customer (`Sara Demo`, Basic, Account `bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb4`): `aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa4` (`X-User-Role: Customer`)

## Module Structure

- `src/PayLink.Api/Database/` — Versioned SQL migrations (`001`–`005`, 20 tables + append-only triggers) and `DatabaseMigrator`
- `src/PayLink.Api/Modules/AccountsAndWallet/` — Customer registration, verification levels, ledger-computed wallets, top-ups, holds, finalization, releases, refunds
- `src/PayLink.Api/Modules/BillerCatalog/` — Public active biller catalog + Admin biller/service/limit/fee/promotion/config management
- `src/PayLink.Api/Modules/Support/` — Support payment search by reference (masked), account block/unblock, customer refund requests & support approval (FR-27)
- `src/PayLink.Api/Modules/Audit/` — Immutable append-only audit log, Admin search, and Admin daily operational totals report (FR-28)
- `src/PayLink.Api/Persistence/` — `IPayLinkStore`, `PostgresPayLinkStore` (`SELECT ... FOR UPDATE`), `InMemoryPayLinkStore`
- `tests/PayLink.Tests/` — Unit, concurrency, API integration, and real PostgreSQL integration tests (set `PAYLINK_TEST_POSTGRES_CONNECTION` or run `docker compose up -d db`)
- `docs/` — [requirements.md](docs/requirements.md), [design/](docs/design/), [patterns/pattern-notes.md](docs/patterns/pattern-notes.md), [prompt-log.md](docs/prompt-log.md), [final-report-draft.md](docs/final-report-draft.md)
