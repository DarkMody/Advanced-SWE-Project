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
- `CustomerInputEncrypted` holds plain JSON: no encryption yet.
- `/api/admin/reconciliation` has no role check.
