# ADR-0010: Resilience configured per dependency, with stand-in processing

- **Status:** Accepted
- **Date:** 2026-11-30
- **Deciders:** Marcio Gadelha

## Context

The Aspire template applies a default resilience pipeline to every `HttpClient`. The card network call has
specific requirements: a total latency budget, limited retries and a business behavior for when the network
is unavailable. Removing the default pipeline client by client would require the
`RemoveAllResilienceHandlers` API, which is marked as experimental.

## Decision

1. Disable the default pipeline in `ServiceDefaults`. Each dependency declares its own resilience.
2. Card network pipeline (from the outside in):

| Strategy | Configuration |
| --- | --- |
| Total timeout | 800 ms |
| Retry | Up to 2 retries, exponential backoff with jitter, starting at 50 ms |
| Circuit breaker | Opens at 50% failures within 10 s (minimum of 20 calls), stays open for 15 s |
| Timeout per attempt | 300 ms |

3. **Stand-in processing (STIP):** when the network is unavailable, purchases under €50 are approved by the
   issuer and marked with `stand_in = 1`; the others are declined with `NETWORK_UNAVAILABLE`.
4. No experimental APIs on the critical path.

## Alternatives considered

| Alternative | Why it was not chosen |
| --- | --- |
| Keep the default pipeline for everything | Generic timeouts and retries that do not fit the 800 ms budget |
| `RemoveAllResilienceHandlers` per client | Experimental API (`EXTEXP0001`), subject to change |
| Decline everything while the network is down | Worse customer experience for low-risk amounts |

## Consequences

**Positive**

- In the experiment of 2026-11-25 (network with 2 s of latency), the circuit opened and calls went from
  about 800 ms to about 0.015 ms, with 20 purchases approved through STIP.
- New services do not inherit implicit resilience: the configuration is always explicit and reviewable.

**Negative and risks**

- The circuit breaker sits inside the retry, so retries count towards `MinimumThroughput` and make the
  circuit open sooner.
- The network call happens inside the SQL transaction; when the network is slow, connections stay busy for
  up to 800 ms and the pool can run out under load.
- STIP takes on credit and fraud risk for small purchases.

**When to revisit**

- In the load tests (Stage 7), if the connection pool runs out while the network is slow: consider calling
  the network before opening the transaction.

## References

- `src/services/authorization/Program.cs`, `NetworkClient.cs`
- [Slow network, 2026-11-25](../../experiments/2026-11-25-rede-lenta.md) (raw log, in Portuguese)
