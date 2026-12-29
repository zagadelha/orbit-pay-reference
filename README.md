# Orbit Pay: Reference Architecture

[![Orbit Pay: teste de carga com falha na rede de cartões](frontend/replay/og.png)](https://zagadelha.github.io/orbit-pay-reference/)

[![CI](https://github.com/zagadelha/orbit-pay-reference/actions/workflows/ci.yml/badge.svg)](https://github.com/zagadelha/orbit-pay-reference/actions/workflows/ci.yml)
[![Coverage](https://img.shields.io/endpoint?url=https%3A%2F%2Fraw.githubusercontent.com%2Fzagadelha%2Forbit-pay-reference%2Fbadges%2Fcoverage.json)](https://github.com/zagadelha/orbit-pay-reference/actions/workflows/ci.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](global.json)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![Live replay](https://img.shields.io/badge/live-replay-257de0)](https://zagadelha.github.io/orbit-pay-reference/#en)

**English** · [Português](README.pt-BR.md)

A card issuer built in .NET 10 that keeps authorizing small purchases when the card network fails, without double charges or lost events. It is designed for **1 million customers and 10 million transactions a month**, with a design target of 500 TPS peaks, and has been load-tested up to 209 TPS on a single machine.

[![Load test replay: the card network slows down, the circuit breaker opens and stand-in processing takes over](docs/media/demo.gif)](https://zagadelha.github.io/orbit-pay-reference/#en)

**[Open the interactive replay](https://zagadelha.github.io/orbit-pay-reference/#en)** · [Watch the 51-second video](docs/media/orbit-pay-reel-en.mp4) · [Read the decisions (ADRs)](docs/en/adr/README.md)

> **Fictional, educational project.** It does not represent any company and has no ties to one. All data is synthetic, and cards are identified only by tokens.

## Results

A 12-minute test on one machine, with the card network slowed to 2 s of latency in the middle of the peak:

| Metric | Result |
| --- | --- |
| Authorizations | 40,852 |
| HTTP errors | 0 |
| Duplicate charges | 0 |
| Discrepancies between SQL, Cosmos DB and Loyalty | 0 |
| Purchases approved in stand-in while the network was failing | 6,747 |
| Median authorization time at peak (100 TPS) | 74 ms, 40 ms of which is the simulated network |
| p99 at peak, outside the chaos window | 145–654 ms, **above the 200 ms target** |

Getting there took five runs and four rounds of fixes. The main gains:

| Problem the test exposed | Before | After | Fix |
| --- | --- | --- | --- |
| Statement lag at 100 TPS | 30 s or more | under 2 s | Batched, parallel projection |
| p99 during chaos, before the circuit opens | 4–6 s | about 2 s | Network call moved outside the SQL transaction ([ADR-0012](docs/en/adr/0012-network-call-outside-the-transaction.md)) |
| Idempotency key reservation | 55 ms | 4 ms | Delayed durability for the reservation only ([ADR-0013](docs/en/adr/0013-delayed-durability-for-the-key-reservation.md)) |
| Loyalty events still pending after the test | 13,071 | 0 | One commit per batch ([ADR-0014](docs/en/adr/0014-loyalty-in-batches.md)) |

The [full experiment](docs/en/experiments/2026-12-12-load-test.md) covers every run, including what is still open.

## Architecture

```mermaid
flowchart LR
    client([Channels]) -->|"POST /v1/authorizations"| auth[Authorization API]
    auth -->|"Polly: timeout, retry, circuit breaker"| net[Card network simulator]
    auth -->|"balance + event, one transaction"| sql[(SQL Server<br/>ledger + outbox)]
    sql --> relay[Outbox relay]
    relay -->|"key = card token"| kafka{{Kafka}}
    kafka --> statements[Statements]
    kafka --> loyalty[Loyalty]
    statements --> cosmos[(Cosmos DB<br/>statements)]
    loyalty --> points[(SQL Server<br/>points)]
    loyalty <-->|"redemption commands"| bus{{Service Bus}}
```

The services send telemetry through OpenTelemetry, with Prometheus and Grafana for metrics. The trace context travels with each event, from the API through the outbox and Kafka.

## Where to look in the code

| Problem | Approach | Code |
| --- | --- | --- |
| A client retries a payment | `Idempotency-Key` with a lease; the same key returns the same response | [AuthorizationHandler.cs](src/services/authorization/AuthorizationHandler.cs) |
| Two purchases compete for the same limit | Atomic conditional `UPDATE`, never read-then-write | [AuthorizationHandler.cs](src/services/authorization/AuthorizationHandler.cs) |
| The database commits but the broker is down | Transactional outbox and a separate relay | [OutboxRelayWorker.cs](src/services/outbox-relay/OutboxRelayWorker.cs) |
| The card network is slow or down | Polly pipeline, plus stand-in approval for purchases under €50 | [Program.cs](src/services/authorization/Program.cs) |
| Kafka delivers an event twice | Idempotent consumers that work in batches | [LoyaltyConsumer.cs](src/services/loyalty/LoyaltyConsumer.cs) |
| Proving that nothing was lost | Reconciliation across all stores after each load test | [reconcile.sql](load-tests/sql/reconcile.sql) |

## Tech stack

| Area | Technology |
| --- | --- |
| Services | .NET 10, ASP.NET Core Minimal APIs, Aspire |
| Data | SQL Server, Cosmos DB, Dapper, DbUp |
| Messaging | Kafka for events, Azure Service Bus for commands |
| Resilience | Polly v8 |
| Observability | OpenTelemetry, Prometheus, Grafana |
| Testing | xUnit, Testcontainers, k6 |

## Getting started

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Docker Desktop](https://www.docker.com/products/docker-desktop/). No cloud account is required: Cosmos DB and Service Bus run as local emulators.

```bash
git clone https://github.com/zagadelha/orbit-pay-reference.git
cd orbit-pay-reference
dotnet run --project OrbitPay.AppHost
```

Open the Aspire dashboard link printed in the terminal. The first start takes longer because Docker has to download the images.

When the services are running, authorize a payment (in Bash or Git Bash):

```bash
curl -k https://localhost:7272/v1/authorizations \
  -H "Content-Type: application/json" \
  -H "Idempotency-Key: demo-001" \
  -d '{ "cardToken": "tok_demo_0001", "amount": 10.00, "currency": "EUR", "merchantId": "m_0001", "mcc": "5411" }'
```

Run the command again with the same key: you get the same `authorizationId`, and the card is charged once. [requests.http](requests.http) has more scenarios, such as blocked cards, insufficient funds and a slow network.

Run the tests (Docker must be running):

```bash
dotnet test
```

To reproduce the load test, follow the [load testing guide](load-tests/README.md) (in Portuguese).

## Repository layout

```text
OrbitPay.AppHost/          Local orchestration with Aspire
OrbitPay.ServiceDefaults/  Shared telemetry, health checks and resilience
src/services/              Authorization, Outbox relay, Statements, Loyalty
src/simulators/            Card network simulator with fault injection
src/migrations/            Database schema (DbUp)
src/data-generator/        Synthetic data: 1 million customers
tests/                     Unit and integration tests
load-tests/                k6 scenario and reconciliation
infra/                     Prometheus and Grafana as code
frontend/replay/           Interactive replay of the load test
tools/run-exporter/        Exports a test run for the replay
docs/en/                   ADRs and load test experiment in English
docs/                      ADRs, experiments and capacity planning in Portuguese
```

The ADRs and the main load test experiment are available in English. Code comments and the remaining documents are in Portuguese.

## Contributing

Questions, ideas and pull requests are welcome, in English or Portuguese. Start with the [contributing guide](CONTRIBUTING.md). To report a vulnerability, follow the [security policy](SECURITY.md).

## Author

Built by **Marcio Gadelha** ([@zagadelha](https://github.com/zagadelha)). If this project helped you, a star helps other people find it.

## License

[MIT](LICENSE)
