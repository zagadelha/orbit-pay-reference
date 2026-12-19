# Contributing to Orbit Pay

Thanks for your interest. Issues and pull requests are welcome in English or Portuguese.

## Before you start

- For a bug or a small fix, open a pull request directly.
- For a new feature or a change to the architecture, open an issue first so we can agree on the approach.
- Report vulnerabilities privately, as described in the [security policy](SECURITY.md).

## Set up and test

You need the .NET 10 SDK and Docker Desktop.

```bash
dotnet build
dotnet test
```

The integration tests start a SQL Server container, so Docker must be running. To run the whole system, use `dotnet run --project OrbitPay.AppHost`.

## Rules the code must follow

1. Every write to the API requires an `Idempotency-Key` header.
2. State and event are saved in the same SQL transaction (outbox). Never publish to Kafka inside a request.
3. Limits change through an atomic conditional `UPDATE`, never by reading and then writing.
4. Events are partitioned by `cardToken`.
5. Consumers are idempotent, because delivery is at-least-once.
6. `traceparent` travels in message headers, never in the payload.
7. Every external call goes through a Polly pipeline with an explicit timeout, and never while a SQL transaction or connection is open.

Never commit secrets, connection strings or real personal data. Never store or log card numbers or CVVs; use `tok_...` tokens.

## Pull requests

1. Create a branch from `main`, for example `feat/short-description`.
2. Include tests with any new code.
3. Use [Conventional Commits](https://www.conventionalcommits.org/): `feat:`, `fix:`, `docs:`, `test:` or `chore:`.
4. Explain why a new package is needed. Prefer what the solution already uses.
5. Record architecture decisions as an ADR, starting from the [template](docs/en/adr/0000-template.md).

Code identifiers are in English. By contributing, you agree that your work is released under the [MIT License](LICENSE).
