# Security policy

Orbit Pay is an educational project. It is not meant to process real payments, and only the latest version on `main` is maintained.

## Reporting a vulnerability

Please do not open a public issue. Use [private vulnerability reporting](https://github.com/zagadelha/orbit-pay-reference/security/advisories/new) and include:

- the affected file or component;
- the steps to reproduce the problem;
- the impact you expect.

There is no guaranteed response time.

## Known limits of the local environment

These choices are intentional and only safe on a developer machine. Do not expose this environment to a network:

- Grafana allows anonymous access as an administrator.
- The APIs have no authentication.
- The card network simulator has an open endpoint for injecting faults.
