# ADR-0009: Events on Kafka, commands on Service Bus

- **Status:** Accepted
- **Date:** 2026-11-30
- **Deciders:** Marcio Gadelha

## Context

The system exchanges two kinds of message with different semantics:

- **Events:** facts that have already happened ("purchase approved"), observed by several services.
- **Commands:** requests for a service to do something ("redeem 100 points"), with a single owner.

## Decision

- **Events** travel through Kafka (Event Hubs on Azure): a retained log, several consumer groups and the
  option to reprocess.
- **Commands** travel through Service Bus: a queue with a single processor, redelivery, a native DLQ and
  duplicate detection by `MessageId`.

Configuration of the `loyalty-redemptions` queue:

| Property | Value | Reason |
| --- | --- | --- |
| `MaxDeliveryCount` | 5 | After 5 failures, the message goes to the DLQ |
| `RequiresDuplicateDetection` | `true` | Discards resends with the same `MessageId` |
| `DuplicateDetectionHistoryTimeWindow` | 5 min | The emulator's maximum; enough for app retries |
| `DeadLetteringOnMessageExpiration` | `true` | An expired command goes to the DLQ instead of disappearing |

The redemption endpoint only sends the command and answers 202 with the `redemptionId`, derived from the
`Idempotency-Key`. It does not write to the database, so as not to reintroduce a *dual write*.

## Alternatives considered

| Alternative | Why it was not chosen |
| --- | --- |
| Commands on Kafka too | No native DLQ or per-message redelivery; a poison command blocks the partition |
| Events on Service Bus Topics | No retention to reprocess history or to backfill new consumers |
| Synchronous redemption over HTTP | Couples the availability of the digital channel to the loyalty service |

## Consequences

**Positive**

- Each flow uses the guarantees that suit its type.
- The customer gets an immediate answer and can follow the redemption status (`PENDING`, `COMPLETED`, `REJECTED`).

**Negative and risks**

- Two messaging technologies to operate and monitor.
- The `PENDING` status can last indefinitely if the processor is down; alerts are needed on the age of the
  queued messages and on the DLQ.
- The default `DefaultMessageTimeToLive` (1 h in the emulator) must be reviewed for production.

**When to revisit**

- If commands appear that need ordering per entity (consider Service Bus sessions).

## References

- `src/services/loyalty/RedemptionProcessor.cs`, `OrbitPay.AppHost/AppHost.cs`
