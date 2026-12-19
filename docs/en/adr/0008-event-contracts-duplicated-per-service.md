# ADR-0008: Event contracts duplicated in each consumer

- **Status:** Accepted (temporary)
- **Date:** 2026-11-30
- **Deciders:** Marcio Gadelha

## Context

The `AuthorizationApproved/Declined` event (version 1) is consumed by Statements and Loyalty. Each service
needs the matching C# record. Sharing a contracts library couples deployments; not sharing it creates
duplication.

## Decision

Each consumer keeps its own copy of the contract, with only the fields it uses. The envelope carries a
`version` field; consumers ignore unknown fields and send unsupported versions to the DLQ.

## Alternatives considered

| Alternative | Why it was not chosen |
| --- | --- |
| Shared NuGet package of contracts | Every contract change requires updating and releasing all services together |
| Schema Registry (Avro/JSON Schema) | Extra infrastructure that is premature with only two consumers |

## Consequences

**Positive**

- Services evolve and are released independently.
- Each consumer states explicitly what it expects from the event.

**Negative and risks**

- Silent divergence between producer and consumers if the producer changes an existing field.
- No automatic compatibility check between versions.

**When to revisit**

- With three or more consumers of the same event, or at the first breaking contract change: adopt a schema
  registry or consumer-driven contract tests.

## References

- `src/services/statements/Models.cs`, `src/services/loyalty/AuthorizationEvent.cs`
