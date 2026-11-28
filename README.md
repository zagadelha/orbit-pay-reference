# Orbit Pay — Arquitetura de Referência

[![CI](https://github.com/zagadelha/orbit-pay-reference/actions/workflows/ci.yml/badge.svg)](https://github.com/zagadelha/orbit-pay-reference/actions/workflows/ci.yml)

Arquitetura de referência para um emissor de cartões de varejo: **1 milhão de clientes, 10 milhões de transações por mês**, com picos de 500 TPS. Event-driven, resiliente e observável de ponta a ponta.

> **Projeto fictício e didático.** Não representa nem tem vínculo com nenhuma empresa. Todos os dados são sintéticos e os cartões são identificados apenas por tokens.

## O que já está implementado

- **Autorização** com idempotência, débito atômico do limite e outbox na mesma transação
- **Outbox relay** publicando eventos no Kafka, com trace propagado da API até a publicação
- **Rede de cartões simulada** com Polly (timeout, retry, circuit breaker) e *stand-in processing* quando a rede cai
- **Testes de integração** com Testcontainers provando idempotência, ausência de saldo negativo sob concorrência e STIP

## Stack

.NET 10 · Aspire · SQL Server · Kafka · Redis · Polly · OpenTelemetry · DbUp + Dapper · xUnit + Testcontainers

## Como rodar localmente

Pré-requisitos: .NET 10 SDK e Docker Desktop.

```bash
dotnet run --project OrbitPay.AppHost
```

Abra o link do dashboard do Aspire que aparece no terminal.

Testes:

```bash
dotnet test
```

## Licença

MIT


