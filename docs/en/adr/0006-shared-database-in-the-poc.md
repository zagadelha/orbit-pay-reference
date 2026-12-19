# ADR-0006: SQL database shared between services in the PoC

- **Status:** Accepted (temporary)
- **Date:** 2026-11-30
- **Deciders:** Marcio Gadelha

## Context

In a microservices architecture, each service should own its data. In the PoC, however, running one Azure
SQL database per service would multiply the monthly cost without adding value to the demonstration.

## Decision

Authorization, Loyalty and the relay use the same `orbitdb` database, with logical boundaries:

- Each service reads and writes only its own tables
  (Authorization: `accounts`, `cards`, `authorizations`, `idempotency_keys`, `outbox`;
  Loyalty: `loyalty_points`, `processed_events`, `loyalty_redemptions`).
- No service queries another service's tables. They always communicate through events or commands.

## Alternatives considered

| Alternative | Why it was not chosen |
| --- | --- |
| One database per service | Multiplied cost on Azure for a one-person PoC |
| Separate schemas in the same database | A good next step; postponed to keep migrations and permissions simple for now |

## Consequences

**Positive**

- Minimal cost and operations.

**Negative and risks**

- Risk of accidental coupling through direct queries between tables of different services.
- Shared contention: a heavy load on one service affects the others.
- The reconciliation uses a `JOIN` between tables of different services; this is acceptable only as an
  operational tool, not as business logic.

**When to revisit**

- Before any use beyond the PoC: split into schemas with their own users, and then into databases.

## References

- `src/migrations/Scripts`
