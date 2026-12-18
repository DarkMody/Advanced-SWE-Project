# PayLink mock billers

Three standalone mock billers for the Biller Integration module. Each one is a separate ASP.NET Core (controllers) project with its own Dockerfile, tests and README. They share no code, on purpose: each is a different "external company".

| Biller | Folder | Style | Port (compose) | Default speed |
|---|---|---|---|---|
| ElectroCo | `ElectroCo/` | REST/JSON, immediate confirmation; API v2 is the PayLink integration contract (v1 remains available for compatibility) | 8081 | 200 ms |
| AquaCo | `AquaCo/` | SOAP-style XML, own field names and result codes, rejects payments above the bill | 8082 | 2 to 4 s |
| TopUpNet | `TopUpNet/` | REST/JSON async: `ACCEPTED` now, callback later | 8083 | callback after 3 s |

All three have the same control surface: `GET/POST /admin/config` (change mode, delay, failure at runtime), `POST /admin/reset`, `GET /health`, and a settlement CSV for the Reconciliation module. See each README for the details.

## Compose snippet (for `docker-compose.yml`)

```yaml
  electroco:
    build: ./mocks/ElectroCo
    environment: { PORT: 8080 }
    ports: ["8081:8080"]

  aquaco:
    build: ./mocks/AquaCo
    environment: { PORT: 8080 }
    ports: ["8082:8080"]

  topupnet:
    build: ./mocks/TopUpNet
    environment:
      PORT: 8080
      # the mock calls this base URL's host from inside the compose network, so the API must be reachable by service name
    ports: ["8083:8080"]
```

Compose uses a lightweight TCP/HTTP healthcheck for all mock containers; each mock also exposes `GET /health` for external checks.

## Which mock covers which hard case

| Hard case | Mock and setting |
|---|---|
| #2 ElectroCo takes 12 s | ElectroCo `delayMs: 12000` (+ `recordPaymentOnTimeout` true/false) |
| #3 AquaCo refuses with an error code | AquaCo `mode: Fail, errorCode` (or pay above the bill: `2001`) |
| #6 TopUpNet calls back twice | TopUpNet `duplicateCallback: true` |
| #7 Settlement lists a payment PayLink has as Failed | Pay through a mock, mark it Failed in PayLink, then read the mock's settlement CSV |
| #8 New biller | Add a new adapter + config only (this folder is the template for a new mock) |
