# Integration of the Member 1, 2 and 3 parts

## Conflicts resolved
| Conflict | Resolution |
|---|---|
| Two `IBillerAdapter` contracts (M1 and M3) | M1's copy removed; Payment Processing calls `IBillerGateway` |
| Unreachable biller: M1 = Unknown, M3 = NotReached | Never sent, so Failed and the hold is released |
| Service field names (`meterNumber`) vs adapter names (`meter_number`) | Adapter names everywhere (seed data, migration 005, one M2 test) |
| `Requerry` typo in appsettings.json | `Requery` |

## Added wiring
- `IPaymentWorkflowStore` and the Biller Integration ports, in `Persistence/*.Payments.cs` (PostgreSQL and in-memory).
- `POST /api/v1/payments/inquiry`, `POST /api/v1/payments` (header `Idempotency-Key`).
- Fee calculator (`Modules/FeesAndCommissions`), background re-query and reconciliation jobs.
- A TopUpNet payment with no answer after the last re-query becomes Unknown.

## Known limits
- Reconciliation reports are stored as JSON (`ReconciliationReports`), not as the ERD tables.
- Reconciliation runs in its own container over the broker (ADR-005); `IEventBus` still lives under `Modules/Notifications/Eventing`.
- `CustomerInputEncrypted` holds plain JSON: no encryption yet.


## Reconciliation endpoint authorization

Privileged and account-bound API endpoints resolve an authenticated principal's user ID claim against the user store and use the persisted role and active flag; they do not trust `X-User-Role`. In Development only, `X-User-Id` is accepted for classroom demos. The Docker Compose API explicitly runs in Development, while the notification and reconciliation worker containers run in Production mode and do not accept the demo identity header. Production API deployments must configure real JWT/OIDC or session authentication; the demo header is not a substitute. Account profile, wallet balance and transaction history are restricted to the owning customer/agent or Support/Admin; unauthenticated users receive no account data. The reconciliation controller does not trust a reviewer name supplied in the body. Support/Admin may view and review items; only Admin may run. Access denials and review/run actions are recorded in the audit log.
