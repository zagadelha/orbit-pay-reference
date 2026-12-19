# ADR-0013: Delayed durability only for the idempotency key reservation

- **Status:** Accepted
- **Date:** 2026-12-11
- **Deciders:** Marcio Gadelha

## Context

[ADR-0012](0012-network-call-outside-the-transaction.md) moved the network call out of the transaction. The
price was two commits per authorization: the key reservation and the effects transaction. Each commit waits
for the transaction log to be *flushed* to disk.

In the next load test, p99 latency with average traffic (4 TPS) rose from about 95 ms to 400–700 ms. The
trace of one authorization showed why: the autocommit `INSERT idempotency_keys` took 55 ms and the other SQL
commands about 2 ms each; the rest was in the final commit, which does not appear as a span. Container CPU
was below 6%: the bottleneck was disk writes, with SQL Server and the Cosmos DB emulator (now with a data
volume) competing for the same Docker Desktop virtual disk.

## Decision

The **reservation** commit uses `DELAYED_DURABILITY = ON`: it confirms in memory and writes the log in
batches, without waiting for the disk. The commit of the **effects transaction** (debit, authorization,
outbox and response) remains fully durable. The database is set to `DELAYED_DURABILITY = ALLOWED`, so only
code that asks for it explicitly uses the delayed mode.

This is safe because the reservation is not a business fact, it is a lease:

- If SQL Server crashes before writing the reservation, it disappears. Step 3 of the request does not find
  the lease and answers 409; the client retries and makes a new reservation.
- The card network received the same `Idempotency-Key`, so the retry does not produce a second approval.
- Nothing that moves money or generates an event depends on the reservation being on disk.

## Alternatives considered

| Alternative | Why it was not chosen |
| --- | --- |
| Go back to a single commit, with the network call inside the transaction | Brings back the pool exhaustion that ADR-0012 solved |
| Delayed durability for the whole database (`FORCED`) | A debit confirmed to the customer could disappear in a crash |
| Keep the reservation in Redis | One more dependency on the critical path and another consistency to reconcile |
| Remove the data volume from the Cosmos DB emulator | Reduces disk contention only in the local environment, and the statement is lost on every restart again |

## Consequences

**Positive**

- One disk wait per authorization, as before ADR-0012, while keeping the network call outside the transaction.
- The rule is explicit in the code and tested (the migration checks `delayed_durability = 1`).

**Negative and risks**

- Anyone reading the code must understand that the reservation can disappear in a crash; the comment in
  `AuthorizationHandler` and this ADR record why.
- The gain depends on the disk. On Azure SQL, the flush is faster than on Docker Desktop, so the effect will
  be smaller.

## References

- [ADR-0012](0012-network-call-outside-the-transaction.md): network call outside the transaction
- `src/migrations/DatabaseMigrator.cs` and `src/services/authorization/AuthorizationHandler.cs`
