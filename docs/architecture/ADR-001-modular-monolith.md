# ADR-001: Modular monolith with ports between modules

- **Status:** Accepted
- **Decision owners:** Member 1 (payment core); module owners implement their own ports.

## Context

The team is building one backend and one PostgreSQL database, while four people own separate domains. A distributed service setup would add network failures and deployment work before the business rules are stable. Direct dependencies between every domain would make parallel changes harder.

## Decision

Keep one deployable ASP.NET application, organized by business module. Payment Processing coordinates the workflow through interfaces: it accepts normalized biller responses from Biller Integration and asks the Wallet/Data module to atomically reserve or settle funds. Adapters keep REST, SOAP, and callback formats out of the payment core. Module contracts use shared identifiers and the status names in the ERD and diagrams.

## Consequences

- One deployment and local Docker Compose remain simple.
- Modules can be developed and tested independently against their interfaces.
- Database transactions can enforce payment and wallet invariants without distributed transactions.
- Modules must not bypass another module's contract to write its tables.
- If throughput later requires service separation, the same ports provide extraction boundaries.
