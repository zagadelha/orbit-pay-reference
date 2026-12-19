# ADR-0014: Loyalty applies events in batches, one transaction per batch

- **Status:** Accepted
- **Date:** 2026-12-12
- **Deciders:** Marcio Gadelha

## Context

Loyalty consumed one event at a time and opened one transaction per event: `INSERT processed_events`,
`UPDATE loyalty_points` and commit. Each commit waits for the log to be *flushed* to disk.

In the 100 TPS load test, Loyalty applied only 25 to 40 events per second and, at the end of the window,
13,071 of 40,424 events were still missing (`loyaltyMissing` in the reconciliation). Once the consumer caught
up with the queue, the same reconciliation returned 0: no event was lost, but the points projection was
minutes behind. There was no metric for the Loyalty queue, so the delay only showed up in the reconciliation.

Statements had already been through the same problem with Cosmos DB (batching and parallelism, without an ADR
of its own).

## Decision

Loyalty reads up to 500 messages that are already available and applies the batch in a single transaction,
with one SQL command:

1. the batch events go in as JSON (`OPENJSON`) into a temporary table, without duplicates;
2. `processed_events` receives only those this consumer has not applied yet (`OUTPUT` returns which ones);
3. the points of the new events are added up per account and applied with `UPDLOCK, HOLDLOCK`.

The offset of each partition only advances after the batch commits (*at-least-once*). Invalid messages go to
the DLQ before the batch. If the batch fails three times, the events are applied one by one, so that one bad
event does not drag the others into the DLQ.

The Loyalty queue becomes a metric (`orbit.loyalty.consumer_lag`) in the "Filas" (queues) panel in Grafana
and in the replay.

## Alternatives considered

| Alternative | Why it was not chosen |
| --- | --- |
| Delayed durability for the Loyalty commits | Confirmed points could disappear in a crash, with the offset already advanced |
| More Loyalty instances | Splits the queue, but each instance still makes one commit per event; and 8 partitions limit it to 8 instances |
| Parallel processing, one transaction per event | More concurrent commits on the same log and lock contention on the busiest accounts |

## Consequences

**Positive**

- One commit per batch: the disk cost is shared by up to 500 events.
- Redeliveries still have no effect, including duplicates within the same batch.

**Negative and risks**

- The trace of an authorization no longer shows Loyalty as a child: the batch span has *links* to the
  authorization traces, as the OpenTelemetry convention recommends for batch consumption.
- A larger batch holds locks on more accounts for longer; points redemption (Service Bus) may wait or hit a
  deadlock, which the batch retry handles.

## References

- [ADR-0004](0004-transactional-outbox-and-idempotency.md): consumer idempotency
- [ADR-0013](0013-delayed-durability-for-the-key-reservation.md): cost of the flush on Docker Desktop
- `src/services/loyalty/LoyaltyBatch.cs` and `tests/.../LoyaltyBatchTests.cs`
