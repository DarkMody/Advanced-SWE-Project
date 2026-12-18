# Biller Integration — open questions and verified status

This file records only unresolved design/operational questions. Previously resolved items are listed first so they are not accidentally re-opened.

## Resolved in the current implementation

- **Unknown / TopUpNet pending after retries:** scheduled re-query includes both `Unknown` and callback-waiting `SentToBiller` payments. After the third non-final answer, `ScheduleNextAsync` transitions a still-`SentToBiller` payment to `Unknown`; its hold is retained and reconciliation can resolve it.
- **Re-query schedule:** 1, 5, and 15 minutes, stored in `QueryAttempts` and `NextQueryAtUtc` so it survives an API restart.
- **Reconciliation request path:** API publishes a request event, and the reconciliation worker runs the service and emits a completion event. Embedded mode remains available for tests/local development.
- **Reconciliation permissions:** persisted user identity/role is used; Support/Admin can read/review, Admin alone can run. Reviewer identity is read from the user store and actions are audited.
- **Notifications:** SMS, Push, and optional Email channels are registered. Email is sent only where an address was supplied; unresolved (`Unknown`) payments remain Push-only.
- **Redis consumer recovery:** idle messages left pending by an old consumer are reclaimed with `XAUTOCLAIM`; failure counters are persisted in Redis before dead-lettering.
- **Database migrations:** migration `008_user_email_address.sql` adds the optional `Users.EmailAddress` field.

## Remaining limitations / decisions

1. **Transactional outbox:** payment state and the Redis publish are not committed atomically. If Redis is unavailable exactly when the API publishes a payment-state event, the payment remains successful but that notification/reconciliation event can be lost. A transactional outbox is the robust follow-up; do not describe the current broker as lossless.
2. **Callback authenticity:** TopUpNet callback processing deduplicates callbacks, but deployment must configure a shared signing secret or another provider-authentication mechanism before exposing the callback endpoint to the public internet. Mock environments do not establish real provider authenticity.
3. **NetCo batch integration:** NetCo is explicitly optional in the brief and is not part of the minimum three live/mock billers. It remains a future integration unless the instructor asks for the optional CSV workflow.
4. **Production providers/secrets:** SMS, Push and Email currently use mock providers. Production provider credentials, secret rotation, delivery webhooks and provider-specific retry semantics remain deployment work.
5. **Identity authentication:** the API now derives roles from the user store and ignores `X-User-Role`. `X-User-Id` is accepted only in Development; production requests need verified principal claims from real JWT/OIDC or session middleware. The classroom demo identity is still not production authentication.

## Verification still required on a machine with .NET and Docker

- Run `dotnet test PayLink.slnx` with PostgreSQL and Redis available; confirm no integration test is skipped unexpectedly.
- Run `docker compose up --build` and exercise the three mock billers, workers, health checks, and rollback.
- Confirm the CI run on branch `FINAL` is green before merging it into `main`.
