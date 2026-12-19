# Experiment: a deadlock caused by NVARCHAR parameters

**English** · [Português](../../experiments/2026-12-19-deadlock-nvarchar.md)

> **Reconstruction.** The problem was found and fixed on 26 November 2026 (commit `f290d49`), but the notes
> from that day were not kept. This document reproduces the defect from the code as it was before the fix.
> All numbers were measured on 19 December 2026.

**Question:** why did simultaneous purchases, with different idempotency keys, deadlock?

**Environment:** SQL Server 2022 (16.0.4325.4) in a container, default collation
`SQL_Latin1_General_CP1_CI_AS`, on the same machine as the other experiments.

## Cause

Dapper sends a C# `string` as `NVARCHAR`. The `idempotency_key` column is `VARCHAR(100)`. Because `NVARCHAR`
takes precedence, SQL Server converts **the column**, row by row (`CONVERT_IMPLICIT`). With this collation, it
stops using the index seek and reads the whole table.

At the time, the authorization did everything in a single transaction:

1. `INSERT` of the key, which keeps an exclusive lock on the new row;
2. the card network call, about 40 ms;
3. `UPDATE ... WHERE idempotency_key = @Key`, which stores the response.

On its own, the scan in step 3 was merely slow. Under concurrency, it had to pass through the rows that the
other transactions had just inserted and still held. Each one waited for the others: a deadlock.

## Measurements

An `idempotency_keys` table with 100,000 rows and the same commands, changing only the parameter type:

| | `NVARCHAR` (before) | `VARCHAR` (after) |
| --- | --- | --- |
| `UPDATE` plan | Clustered index scan | Direct seek by key |
| `CONVERT_IMPLICIT` on the column | Yes | No |
| Logical reads per `UPDATE` | 6,296 | 3 |
| `SELECT` by key, on average | 24–26 ms | about 1 ms |
| 500 transactions, 50 at a time | **10 committed, 490 deadlocks** | **500 committed, 0 deadlocks** |
| Total time for the 500 | 67 s | 1.1–1.3 s |

The test ran twice, with the same counts. In each round of 50 `NVARCHAR` transactions, only one survived.
Transactions are not retried after a deadlock, and all 50 start together: this is a worst case, not a
prediction of the error rate in production.

In the project's own code, the test `Duzentas_compras_paralelas_nunca_deixam_o_saldo_negativo` ("two hundred
parallel purchases never leave the balance negative") shows the same thing:

| `AuthorizationHandler` | Result |
| --- | --- |
| Before commit `f290d49` | Fails with error 1205 (deadlock) |
| With commit `f290d49` | Passes |

## Fix

Parameters for `VARCHAR` columns use `DbString` with `IsAnsi = true` and the column length:

```csharp
private static DbString Ansi(string value, int length) =>
    new() { Value = value, IsAnsi = true, Length = length };
```

The rule is in [ADR-0005](../adr/0005-dbup-and-dapper-on-the-critical-path.md). Later,
[ADR-0012](../adr/0012-network-call-outside-the-transaction.md) moved the network call out of the
transaction, which also shortened the time these locks are held.

## What we learned

1. **With little data, the defect does not show.** The query returns the right result; only the plan and
   concurrency reveal the problem.
2. **A scan inside a transaction is not just slow.** It competes for locks on rows it has no interest in.
3. **The concurrency test against a real SQL Server catches the defect.** An in-memory database
   reproduces neither the conversion nor the locks.

## How to reproduce

With Docker running, from the repository root:

```bash
git worktree add --detach ../orbit-deadlock f290d49
cd ../orbit-deadlock
git show f290d49^:src/services/authorization/AuthorizationHandler.cs > src/services/authorization/AuthorizationHandler.cs
dotnet test tests/OrbitPay.Authorization.IntegrationTests   # fails with a deadlock

git checkout -- src
dotnet test tests/OrbitPay.Authorization.IntegrationTests   # passes
```
