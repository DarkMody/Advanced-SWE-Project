# Patterns owned by Biller Integration / Reconciliation

| Pattern | Problem it solves | Folders |
|---|---|---|
| Adapter + Factory | Three billers, three protocols; a new biller or an API change must not touch the core | `src/PayLink.Api/BillerIntegration/Adapters/`, `Contracts/`, `Gateway/` |
| Command | Re-query Unknown payments after 1 / 5 / 15 minutes, restart-safe and testable | `src/PayLink.Api/BillerIntegration/Requery/` |

Notes: [adapter-factory.md](adapter-factory.md), [command-requery.md](command-requery.md).

# Patterns owned by Fees and Notifications (Member 4)

| Pattern | Problem it solves | Folders |
|---|---|---|
| Strategy | Four fee models and a promotion without `if` chains; values from configuration | `src/PayLink.Api/Modules/FeesAndCommissions/` |
| Observer | Payment state change tells SMS, push (later email) without coupling; one failure never stops the others | `src/PayLink.Api/Modules/Notifications/` |

Notes: [strategy-fees.md](strategy-fees.md), [observer-notifications.md](observer-notifications.md).
