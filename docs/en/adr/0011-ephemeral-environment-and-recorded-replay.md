# ADR-0011: Ephemeral environment and recorded replay instead of a 24/7 environment

- **Status:** Accepted
- **Date:** 2026-12-07
- **Deciders:** Marcio Gadelha

## Context

The public goal of the PoC is to show how the architecture behaves under load: 1 million customers, about
10 million authorizations a month (3.9 TPS on average) and peaks of 500 TPS, with the card network failing
in the middle of the test. [ADR-0003](0003-container-apps-for-the-poc-and-aks-as-target.md) proposed
keeping the PoC online 24/7 on Azure Container Apps.

An always-on environment has a recurring cost (SQL, Cosmos DB, Event Hubs, Service Bus and minimum
replicas) but shows nothing relevant most of the time: without traffic, the dashboards are empty.
Generating continuous synthetic traffic just to keep them alive would raise the cost and process data for
no purpose. This is a one-person project on a personal budget.

## Decision

Run the load test once, in an ephemeral environment, record the telemetry and publish the run as a static
replay. There is no permanent environment.

1. The environment starts from the Aspire AppHost: locally on Docker Desktop or, for larger volumes, on a
   VPS rented by the hour and destroyed at the end.
2. k6 generates the load (steady, peak and spike scenarios) and injects chaos into the card network.
3. The services export metrics to Prometheus over OTLP. At the end, `tools/run-exporter` reads the test
   window and generates `frontend/replay/run.json`.
4. The reconciliation (duplicate charges, SQL × Cosmos DB × Loyalty discrepancies, negative balances) is
   measured after the test and added to `run.json` through `--script`.
5. The replay (`frontend/replay/index.html`) is a static page that plays the run back. Together with the
   video and the repository, it is the published material.
6. A live demo, when needed, takes the same path: `azd up` on Azure Container Apps, the demo, and
   `azd down` on the same day. AKS remains documented as the production target.

## Alternatives considered

| Alternative | Why it was not chosen |
| --- | --- |
| Azure Container Apps 24/7 (ADR-0003) | Recurring cost with the managed services; empty dashboards without traffic |
| Permanent VPS with Docker/Podman | Cheaper, but still recurring; requires patching and public exposure of Grafana and the APIs |
| Continuous synthetic traffic | Permanent cost and processing with no new information after the first run |
| Screenshots and video only | No way to explore the run or check the numbers; the replay keeps the data browsable |

## Consequences

**Positive**

- Zero cost outside the runs; each run costs hours of infrastructure and can be measured.
- The result is reproducible and versioned: the official `run.json` lives in the repository with the code
  that generated it.
- No endpoint, Grafana or database is exposed to the internet.

**Negative and risks**

- The replay shows a past run, not the live system. The page makes this explicit ("Recording of a real
  test").
- The Azure deployment is exercised less often. Mitigation: keep `azd up` working and record the last date
  it was tested.
- Local results depend on the machine. The environment's capacity is recorded in `run.json`, and the
  extrapolation to 500 TPS is explained in `docs/capacity-planning.md`.

**When to revisit**

- If other people need a shared environment, or if tests become recurring (for example, a load test for
  every release).
- If cloud credits become available that cover a permanent environment at no personal cost.

## References

- [ADR-0003](0003-container-apps-for-the-poc-and-aks-as-target.md), superseded by this ADR
- `tools/run-exporter` and `frontend/replay`
- [Capacity planning](../../capacity-planning.md) (in Portuguese)
