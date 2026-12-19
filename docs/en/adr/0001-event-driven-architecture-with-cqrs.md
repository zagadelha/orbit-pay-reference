# ADR-0001: Event-driven architecture with CQRS

- **Status:** Accepted
- **Date:** 2026-11-30
- **Deciders:** Marcio Gadelha

## Context

Orbit Pay simulates a retail card issuer with 1 million customers and 10 million transactions a month
(about 3.9 TPS on average), with expected peaks of 500 TPS. Authorizing a purchase must take less than
200 ms at p99, while statements, loyalty points and fraud detection can lag by a few seconds. Reads
(statements, balance, points) outnumber writes by 5 to 10 times.

## Decision

Only the authorization is synchronous. Every effect that follows the authorization commit is propagated
through events and processed asynchronously by independent consumers. The statement read model is
separate from the write model (CQRS): writes go to SQL on the critical path, and reads are projected
into Cosmos DB.

## Alternatives considered

| Alternative | Why it was not chosen |
| --- | --- |
| Transactional monolith (everything in one request) | Each new effect adds latency to the authorization and couples the availability of all modules |
| Microservices with chained synchronous calls | Latency and failures add up along the chain; one slow consumer takes the authorization down |
| Full event sourcing | Rebuilding state and evolving events is disproportionately complex for a PoC |

## Consequences

**Positive**

- The authorization absorbs peaks without depending on consumer speed.
- New effects (for example, notifications) are added as new consumers, without touching the critical path.
- Statement queries put no load on the transactional database.

**Negative and risks**

- Eventual consistency: a customer may pay and not see the purchase on the statement for a few seconds.
  The interface needs to show states such as "pending".
- Every consumer must be idempotent, because delivery is *at-least-once*.
- The source (SQL) and the projections (Cosmos DB, points) need periodic reconciliation.

**When to revisit**

- If the projection delay (`orbit.statements.projection_delay`) repeatedly exceeds 2 s at p95.
- If a requirement appears for strong reads right after a write that the "pending" pattern cannot meet.

## References

- [ADR-0004](0004-transactional-outbox-and-idempotency.md), [ADR-0009](0009-events-on-kafka-and-commands-on-service-bus.md)
