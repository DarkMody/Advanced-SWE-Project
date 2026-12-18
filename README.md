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

### Using Swagger UI

Open `http://localhost:8080/swagger` (the site root redirects there). Every endpoint is listed and **Try it out** is on by default.

- **Authorize (Development only):** set `X-User-Id` (the `userId` returned by `POST /api/v1/accounts/register`, or one of the seeded demo user IDs below). The API loads the role from the user record; `X-User-Role` is ignored. In non-Development environments, identity must come from an authenticated principal/verified claims.
- **Security note:** the Development `X-User-Id` header is a classroom/demo identity mechanism, not authentication. Do not expose the Development configuration to the public internet or use it with real customer or payment data. A caller can forge a user ID. Production deployment must configure authentication middleware (JWT/OIDC or a trusted session provider) and derive identity/roles from verified claims.
- **`Idempotency-Key`**: `POST /api/v1/payments` has its own header field. Leave it as `auto` for a new random key on every Execute, or type your own key to test idempotent replays (same key and body) and conflicts (same key, different body).

## Local Development & Tests

```bash
dotnet restore
dotnet build --configuration Release --no-restore
dotnet test --configuration Release --no-build --verbosity normal
```

> Note: If running on a machine with only the .NET 8 SDK installed, pass `-p:PayLinkTargetFramework=net8.0` to `dotnet restore/build/test`. The default target framework remains `net10.0` for CI and Docker.

## Seeded Demo Data

Database migrations (`src/PayLink.Api/Database/Migrations/001..008`) run automatically on startup against PostgreSQL (and are mirrored in `InMemoryPayLinkStore` when no DB connection string is configured):

- **Billers:** `ELECTROCO` (REST/JSON), `AQUACO` (SOAP/XML), `TOPUPNET` (Async Callback), `NETCO` (Batch CSV)
- **Development demo users (use `X-User-Id`; `X-User-Role` is ignored):**
  - Admin: `aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1`
  - Support: `aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa2`
  - Agent (`TERM-001`, Account `bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb3`): `aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa3`
  - Customer (`Sara Demo`, Basic, Account `bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb4`): `aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa4`

## Module Structure

- `src/PayLink.Api/Database/` — Versioned SQL migrations (`001`–`008`, 21 domain tables + migration tracking table and append-only triggers) and `DatabaseMigrator`
- `src/PayLink.Api/Modules/AccountsAndWallet/` — Customer registration, verification levels, ledger-computed wallets, top-ups, holds, finalization, releases, refunds
- `src/PayLink.Api/Modules/BillerCatalog/` — Public active biller catalog + Admin biller/service/limit/fee/promotion/config management
- `src/PayLink.Api/Modules/Support/` — Support payment search by reference (masked), account block/unblock, customer refund requests & support approval (FR-27)
- `src/PayLink.Api/Modules/Audit/` — Immutable append-only audit log, Admin search, and Admin daily operational totals report (FR-28)
- `src/PayLink.Api/BillerIntegration/` — Biller adapters (ElectroCo v2, AquaCo, TopUpNet), gateway, Unknown re-query (Command), TopUpNet callbacks, nightly reconciliation (event-driven: `reconciliation-worker`, ADR-005); mock billers live in `mocks/`
- `src/PayLink.Api/Persistence/` — `IPayLinkStore`, `PostgresPayLinkStore` (`SELECT ... FOR UPDATE`), `InMemoryPayLinkStore`
- `tests/PayLink.Tests/` — Unit, concurrency, API integration, and real PostgreSQL integration tests (set `PAYLINK_TEST_POSTGRES_CONNECTION` or run `docker compose up -d db`)
- `docs/` — [requirements.md](docs/requirements.md), [design/](docs/design/), [patterns/pattern-notes.md](docs/patterns/pattern-notes.md), [prompt-log.md](docs/prompt-log.md), [final-report-draft.md](docs/final-report-draft.md)
