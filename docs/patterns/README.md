# Patterns owned by Biller Integration / Reconciliation

| Pattern | Problem it solves | Folders |
|---|---|---|
| Adapter + Factory | Three billers, three protocols; a new biller or an API change must not touch the core | `src/PayLink.Api/BillerIntegration/Adapters/`, `Contracts/`, `Gateway/` |
| Command | Re-query Unknown payments after 1 / 5 / 15 minutes, restart-safe and testable | `src/PayLink.Api/BillerIntegration/Requery/` |

Notes: [adapter-factory.md](adapter-factory.md), [command-requery.md](command-requery.md).
