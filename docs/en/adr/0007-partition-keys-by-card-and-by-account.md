# ADR-0007: Partition key by card in the stream and by account in the statement

- **Status:** Accepted
- **Date:** 2026-11-30
- **Deciders:** Marcio Gadelha

## Context

Two partitioning choices affect ordering, load distribution and query cost:

- In Kafka, the key defines which partition an event goes to and, therefore, the ordering guarantee.
- In Cosmos DB, the partition key defines how documents are distributed and which queries are cheap.

The credit limit belongs to the **account**, shared between the main cardholder and additional cards. The
original roadmap planned `/customerId` as the partition key for statements.

## Decision

- **Kafka:** key = `cardToken`. It guarantees ordering per card (for example, a purchase before its
  reversal) and spreads the load well across the 8 partitions.
- **Cosmos DB (`statements`):** partition key = `/accountId`. Statements are queried by account, showing
  the main and additional cards together, and the event already carries the `accountId`.

## Alternatives considered

| Alternative | Why it was not chosen |
| --- | --- |
| Kafka by `accountId` | Ordering per account, but accounts with many cards concentrate load on one partition |
| Cosmos DB by `/customerId` | Would require enriching the event; a customer can have more than one account |
| Cosmos DB by `/cardToken` | Querying an account statement would become a cross-partition query |

## Consequences

**Positive**

- Statement queries hit a single logical partition.
- Ordering is preserved at the level the business rules depend on (the card).

**Negative and risks**

- Events for different cards of the same account can be processed in parallel and out of order relative to
  each other. Consumers that aggregate by account (Loyalty) need concurrency control
  (`UPDLOCK, HOLDLOCK` in the points upsert).
- Corporate accounts with very high volume can create a hot partition in Cosmos DB.

**When to revisit**

- If Cosmos DB metrics show 429 errors concentrated in a few partitions (consider a hierarchical key).

## References

- `src/services/statements/StatementsProjector.cs`, `src/services/loyalty/LoyaltyConsumer.cs`
