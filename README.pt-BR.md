# Orbit Pay — Arquitetura de Referência

[![CI](https://github.com/zagadelha/orbit-pay-reference/actions/workflows/ci.yml/badge.svg)](https://github.com/zagadelha/orbit-pay-reference/actions/workflows/ci.yml)
[![Cobertura de testes](https://img.shields.io/endpoint?url=https%3A%2F%2Fraw.githubusercontent.com%2Fzagadelha%2Forbit-pay-reference%2Fbadges%2Fcoverage.json)](https://github.com/zagadelha/orbit-pay-reference/actions/workflows/ci.yml)

Arquitetura de referência para um emissor de cartões de varejo: **1 milhão de clientes, 10 milhões de transações por mês**, com picos de 500 TPS. Event-driven, resiliente e observável de ponta a ponta.

[English](README.md) · **Português**

[![Replay do teste de carga: a rede de cartões fica lenta, o circuit breaker abre e o stand-in assume](docs/media/demo.gif)](https://zagadelha.github.io/orbit-pay-reference/#pt)

> **Projeto fictício e didático.** Não representa nem tem vínculo com nenhuma empresa. Todos os dados são sintéticos e os cartões são identificados apenas por tokens.

## O que já está implementado

- **Autorização** com idempotência, débito atômico do limite e outbox na mesma transação; a chamada à rede de cartões fica fora da transação ([ADR-0012](docs/adr/0012-chamada-a-rede-fora-da-transacao.md))
- **Outbox relay** publicando eventos no Kafka, com trace propagado da API até a publicação
- **Rede de cartões simulada** com Polly (timeout, retry, circuit breaker) e *stand-in processing* quando a rede cai
- **Projeções** consumidas em lote e idempotentes: extrato no Cosmos DB e pontos de fidelidade no SQL
- **Observabilidade**: OpenTelemetry, Prometheus e dashboards do Grafana como código, com as filas de cada consumidor
- **Teste de carga** com k6 (pico, caos na rede e rajada) e **reconciliação** entre SQL, Cosmos e Loyalty
- **Replay** do teste gravado, em `frontend/replay`
- **Testes** de integração com Testcontainers e unitários; 14 [ADRs](docs/adr/README.md)

## Resultados

Teste de 12 minutos, até 209 TPS, com a rede de cartões a 2 s no meio do pico: 40 852 autorizações,
0 erros, 0 cobranças duplicadas e 0 divergências entre SQL, Cosmos e Loyalty. Cinco execuções e quatro
correções até lá: [o experimento completo](docs/experiments/2026-12-12-teste-de-carga.md).

**[Ver o replay do teste](https://zagadelha.github.io/orbit-pay-reference/#pt)**: a execução gravada,
com throughput, latência, circuit breaker, atraso do extrato e reconciliação, em português e inglês.

## Stack

.NET 10 · Aspire · SQL Server · Cosmos DB · Kafka · Service Bus · Polly · OpenTelemetry · DbUp + Dapper · xUnit + Testcontainers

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

## Como contribuir

Veja o [guia de contribuição](CONTRIBUTING.md) e a [política de segurança](SECURITY.md), ambos em inglês. Issues e PRs podem ser em português.

## Licença

[MIT](LICENSE)
