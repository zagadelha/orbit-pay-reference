# ADR-0005: DbUp and Dapper for data access on the critical path

- **Status:** Accepted
- **Date:** 2026-11-30
- **Deciders:** Marcio Gadelha

## Context

The critical path depends on precise SQL: an atomic conditional debit
(`UPDATE ... WHERE available >= @amount`), reading the outbox with `UPDLOCK, READPAST`, and filtered
indexes. At 500 TPS, we need to know exactly which commands reach the database.

## Decision

Use **DbUp** for migrations (numbered `.sql` scripts, embedded in the DLL and applied by a project that
runs before the services) and **Dapper** for data access in the services on the critical path.

Rules:

- A script that has been applied is never edited; changes go into a new script.
- Parameters for `VARCHAR` columns use `DbString` with `IsAnsi = true` and the column length.

## Alternatives considered

| Alternative | Why it was not chosen |
| --- | --- |
| EF Core with generated migrations | Generated SQL and change tracking make fine control of the critical path harder |
| Manual scripts without a tool | No history of applied versions and no automatic execution |

## Consequences

**Positive**

- Every SQL decision is explicit and can be reviewed in the repository.
- The same `DatabaseMigrator` is used by the AppHost and by the Testcontainers tests.

**Negative and risks**

- More hand-written code for simple CRUD operations.
- Pitfalls an ORM would hide become visible. For example, strings sent as `NVARCHAR` against `VARCHAR`
  columns forced scans and caused a deadlock under concurrency (fixed with `DbString`).

**When to revisit**

- For administrative services with a lot of CRUD, where EF Core can be adopted with its own ADR.

## References

- `src/migrations`
- [Deadlock with NVARCHAR parameters](../experiments/2026-12-19-nvarchar-deadlock.md), reconstructed on 2026-12-19
