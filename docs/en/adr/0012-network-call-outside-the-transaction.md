# ADR-0012: Card network call outside the SQL transaction

- **Status:** Accepted
- **Date:** 2026-12-11
- **Deciders:** Marcio Gadelha

## Context

The authorization used to open a transaction, reserve the `Idempotency-Key`, read the card, **call the card
network** and only then debit the balance, write the authorization and the outbox, and commit. The network
call has a budget of up to 800 ms in Polly ([ADR-0010](0010-resilience-configured-per-dependency.md)).

In the load test with chaos (100 TPS, network with 2 s of latency), the authorization p99 reached 3.9 s,
6 s and 4.1 s, far above Polly's 800 ms. The extra time was queueing: each request held a connection, a
transaction and the key lock for almost 1 s. At 100 TPS, that is 80 to 100 connections busy at once, the
default limit of the SqlClient pool. Latency only dropped when the circuit breaker opened and the call
started failing immediately. Until the previous version of the metrics, the histogram ended at 2 s and hid
the problem.

## Decision

No transaction or connection stays open during an external call. The authorization now has three steps:

1. **Reservation:** writes the key with `status_code NULL` (pending) in autocommit and reads the card. The
   returned `created_at` is the *lease* of whoever made the reservation.
2. **Card network:** the connection goes back to the pool during the call.
3. **Effects:** a short transaction confirms that the reservation still belongs to this request
   (`created_at = lease`), runs the conditional `UPDATE` on the balance, and writes the authorization, the
   outbox and the response for the key.

Rules that come with the decision:

- A resend that arrives while the key is pending gets a **409 "still being processed"**, like the Stripe
  API. Before, it stayed blocked on the lock until the first request finished.
- If the request fails before the commit (error, cancellation), the reservation is deleted so the client
  can try again.
- If the process crashes between the reservation and the commit, a resend with the **same body** can take
  over the pending reservation after 30 s. Step 3 of the original request checks the lease and gives up if
  the reservation was taken over, so only one of the two writes the debit.
- The card network receives the same `Idempotency-Key`; a request that was taken over does not produce a
  second approval there.

## Alternatives considered

| Alternative | Why it was not chosen |
| --- | --- |
| Increase the pool (`Max Pool Size`) | Moves the queue to SQL Server: more sessions with open locks and more memory, and the limit returns at another load |
| Reduce the Polly timeout | Shortens the time held, not the problem; and increases false declines when the network is merely slow |
| Saga with authorization state (PENDING → APPROVED) | Correct at a larger scale, but requires a state table and a compensator; the reservation with a lease solves it with the current schema |

## Consequences

**Positive**

- The connection is busy only for the milliseconds SQL needs; network latency no longer exhausts the pool.
- The idempotency key lock does not span the external call either.
- The test `Com_a_rede_lenta_a_conexao_volta_ao_pool_durante_a_chamada` ("with a slow network, the
  connection returns to the pool during the call") enforces the rule with a pool of one connection.

**Negative and risks**

- The client must treat 409 as "try again". Concurrent resends with the same key, which used to wait and
  get a 200, can now get a 409.
- An abandoned reservation blocks the key for 30 s.
- The lease relies on `created_at` being equal as `DATETIME2`; the parameter is sent as `DATETIME2` (Dapper's
  default, `DATETIME`, would round and never match).

## References

- [ADR-0004](0004-transactional-outbox-and-idempotency.md): outbox and idempotency
- [ADR-0010](0010-resilience-configured-per-dependency.md): Polly budget and STIP
- `src/services/authorization/AuthorizationHandler.cs`
- [Load test experiment](../experiments/2026-12-12-load-test.md) and `load-tests/`: runs before and after
