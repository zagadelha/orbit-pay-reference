# Architecture Decision Records

**English** · [Português](../../adr/README.md)

The architecture decisions behind Orbit Pay. Each ADR describes the context, the decision, the
alternatives that were rejected and the consequences accepted.

If you only read three, start with [0004](0004-transactional-outbox-and-idempotency.md) (outbox and
idempotency), [0010](0010-resilience-configured-per-dependency.md) (resilience) and
[0012](0012-network-call-outside-the-transaction.md) (what the chaos test exposed).

## Index

| ADR | Decision | Status |
| --- | --- | --- |
| [0001](0001-event-driven-architecture-with-cqrs.md) | Event-driven architecture with CQRS | Accepted |
| [0002](0002-kafka-locally-and-event-hubs-on-azure.md) | Kafka locally and Event Hubs on Azure, through the same client | Accepted |
| [0003](0003-container-apps-for-the-poc-and-aks-as-target.md) | Azure Container Apps for the PoC and AKS as the production target | Superseded by [0011](0011-ephemeral-environment-and-recorded-replay.md) |
| [0004](0004-transactional-outbox-and-idempotency.md) | Transactional outbox and end-to-end idempotency | Accepted |
| [0005](0005-dbup-and-dapper-on-the-critical-path.md) | DbUp and Dapper on the critical path | Accepted |
| [0006](0006-shared-database-in-the-poc.md) | SQL database shared between services in the PoC | Accepted (temporary) |
| [0007](0007-partition-keys-by-card-and-by-account.md) | Partition by card in the stream and by account in the statement | Accepted |
| [0008](0008-event-contracts-duplicated-per-service.md) | Event contracts duplicated in each consumer | Accepted (temporary) |
| [0009](0009-events-on-kafka-and-commands-on-service-bus.md) | Events on Kafka, commands on Service Bus | Accepted |
| [0010](0010-resilience-configured-per-dependency.md) | Resilience configured per dependency, with STIP | Accepted |
| [0011](0011-ephemeral-environment-and-recorded-replay.md) | Ephemeral environment and recorded replay instead of a 24/7 environment | Accepted |
| [0012](0012-network-call-outside-the-transaction.md) | Card network call outside the SQL transaction | Accepted |
| [0013](0013-delayed-durability-for-the-key-reservation.md) | Delayed durability only for the idempotency key reservation | Accepted |
| [0014](0014-loyalty-in-batches.md) | Loyalty applies events in batches, one transaction per batch | Accepted |

## Creating a new ADR

1. Copy `0000-template.md` to `NNNN-short-title.md`, using the next free number.
2. Start with the status **Proposed** and open a PR for discussion.
3. When it is merged, change the status to **Accepted**.
4. Accepted ADRs are not rewritten. If the decision changes, create a new ADR and mark the old one as
   **Superseded by ADR-XXXX**.

Each ADR exists in English here and in Portuguese in [docs/adr](../../adr/README.md). You can write in
either language; the translation can come later.
