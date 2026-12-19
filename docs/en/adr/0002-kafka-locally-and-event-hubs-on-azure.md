# ADR-0002: Kafka locally and Event Hubs on Azure, through the same client

- **Status:** Accepted
- **Date:** 2026-11-30
- **Deciders:** Marcio Gadelha

## Context

The transaction stream needs ordering per card, retention for reprocessing and several consumer groups
reading the same event. The target on Azure is Event Hubs. Locally, the environment starts with Aspire,
and the Event Hubs emulator adds weight and behaves differently.

## Decision

Use the Kafka protocol in every environment, with the `Confluent.Kafka` client. Locally, a Kafka broker
in a container (with a persistent volume). On Azure, the Event Hubs Kafka endpoint (Standard tier or
higher). Only the connection string changes between environments.

The `card-transactions` topic has 8 partitions, and the message key is the `cardToken`, which guarantees
ordering per card.

## Alternatives considered

| Alternative | Why it was not chosen |
| --- | --- |
| Native Event Hubs SDK + local emulator | One more heavy emulator and an SDK with no equivalent outside Azure |
| Managed Kafka (Confluent Cloud) on Azure too | Cost and one more vendor for a PoC on a personal budget |
| Service Bus Topics for events | No retention for reprocessing and no independent reading of the history per group |

## Consequences

**Positive**

- The producer and consumer code is identical locally and in the cloud.
- Portability: the same application runs on any Kafka-compatible broker.

**Negative and risks**

- The Event Hubs Kafka endpoint does not support every Kafka API (for example, transactions and
  compaction depend on the tier). The code must not rely on them.
- Different limits: on Standard, each throughput unit accepts about 1 MB/s or 1,000 events/s of ingress,
  and retention is at most 7 days.
- Locally, without a persistent volume, Kafka loses its history on every restart (incident recorded in
  [ADR-0004](0004-transactional-outbox-and-idempotency.md)).

**When to revisit**

- If the project needs Kafka features that Event Hubs does not support.
- If 7 days of retention is no longer enough for the consumers (consider Premium or capture to Blob).

## References

- `OrbitPay.AppHost/AppHost.cs`, `src/services/outbox-relay`
