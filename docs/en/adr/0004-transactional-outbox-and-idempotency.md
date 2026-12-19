# ADR-0004: Transactional outbox and end-to-end idempotency

- **Status:** Accepted (item 1 updated by [ADR-0012](0012-network-call-outside-the-transaction.md))
- **Date:** 2026-11-30
- **Deciders:** Marcio Gadelha

## Context

The authorization must change the balance and publish an event. Writing to the database and publishing to
the broker as separate operations (*dual write*) leaves inconsistent state when one of them fails. On top
of that, the app, the gateway and Polly all retry, so the same purchase can arrive several times.

## Decision

1. **Idempotency at the entry point:** every write requires the `Idempotency-Key` header. The key is
   stored in the same transaction as the authorization. A repeat returns the stored response; the same key
   with a different body is rejected (422). *Since ADR-0012, the key is reserved before the network call
   and confirmed in the authorization transaction; a repeat that finds the key still pending gets a 409.*
2. **Outbox:** the event is written to the `outbox` table in the same SQL transaction as the debit. A
   relay publishes pending events in batches, using `UPDLOCK, READPAST` and a filtered index on the
   pending rows.
3. **Idempotent consumers:** delivery is *at-least-once*. Each consumer guarantees that reprocessing an
   event does not change the result (see the table below).
4. **The outbox is the source of truth for events.** A new consumer, or one that lost its history, is
   backfilled by republishing from the outbox.

| Consumer | Type of operation | Mechanism |
| --- | --- | --- |
| Statements | Write a document | Upsert with `id = eventId` |
| Loyalty | Add points (not idempotent) | `processed_events` table in the same transaction |
| Redemptions | Debit points (command) | `redemption_id` as the primary key |

## Alternatives considered

| Alternative | Why it was not chosen |
| --- | --- |
| Publish to Kafka inside the request | *Dual write*; the authorization latency then depends on the broker |
| Change Data Capture (Debezium) | More infrastructure and coupling to the table format |
| Distributed transactions (2PC) | Not supported by Event Hubs, and costly for availability |

## Consequences

**Positive**

- No event is lost and no purchase is charged twice, as proven by integration tests (100 requests with
  the same key produce 1 authorization).
- Safe backfill: on 2026-11-29, the points reconciliation showed 135 against an expected 1,335 because the
  local Kafka kept no history. Republishing the whole outbox fixed the gap without duplicating effects.

**Negative and risks**

- The outbox grows continuously and needs a retention or archiving policy.
- With more than one relay instance, events for the same card can be published out of order. The PoC
  keeps a single instance.
- The relay adds delay (measured in `orbit.outbox.lag`).

**When to revisit**

- When scaling the relay horizontally (consider leader election or a partitioned outbox).
- When the outbox volume calls for archiving.

## References

- `src/services/authorization/AuthorizationHandler.cs`, `src/services/outbox-relay`
- [Outbox backfill, 2026-11-29](../../experiments/2026-11-29-backfill-outbox.md) (in Portuguese)
