# ADR-0009: Eventos no Kafka, comandos no Service Bus

- **Status:** Aceita
- **Data:** 2026-11-30
- **Decisores:** Marcio Gadelha

## Contexto

O sistema troca dois tipos de mensagem com semânticas diferentes:

- **Eventos:** fatos que já aconteceram ("compra aprovada"), observados por vários serviços.
- **Comandos:** pedidos para que um serviço faça algo ("resgatar 100 pontos"), com um único responsável.

## Decisão

- **Eventos** trafegam pelo Kafka (Event Hubs no Azure): log retido, vários grupos de consumidores,
  reprocessamento possível.
- **Comandos** trafegam pelo Service Bus: fila com um único processador, redelivery, DLQ nativa e
  detecção de duplicatas por `MessageId`.

Configuração da fila `loyalty-redemptions`:

| Propriedade | Valor | Motivo |
| --- | --- | --- |
| `MaxDeliveryCount` | 5 | Depois de 5 falhas, a mensagem vai para a DLQ |
| `RequiresDuplicateDetection` | `true` | Descarta reenvios com o mesmo `MessageId` |
| `DuplicateDetectionHistoryTimeWindow` | 5 min | Limite máximo do emulador; suficiente para retries do app |
| `DeadLetteringOnMessageExpiration` | `true` | Comando expirado vai para a DLQ em vez de sumir |

O endpoint de resgate apenas envia o comando e responde 202 com o `redemptionId`, derivado da
`Idempotency-Key`. Ele não grava no banco, para não reintroduzir *dual write*.

## Alternativas consideradas

| Alternativa | Por que não foi escolhida |
| --- | --- |
| Comandos também no Kafka | Sem DLQ e redelivery por mensagem nativos; um comando "venenoso" bloqueia a partição |
| Eventos no Service Bus Topics | Sem retenção para reprocessar o histórico nem para backfill de novos consumidores |
| Resgate síncrono via HTTP | Acopla a disponibilidade do canal digital ao serviço de fidelidade |

## Consequências

**Positivas**

- Cada fluxo usa as garantias adequadas ao seu tipo.
- O cliente recebe resposta imediata e acompanha o status do resgate (`PENDING`, `COMPLETED`, `REJECTED`).

**Negativas e riscos**

- Duas tecnologias de mensageria para operar e monitorar.
- O status `PENDING` pode durar indefinidamente se o processador ficar fora; precisa de alerta sobre a
  idade das mensagens na fila e sobre a DLQ.
- O padrão de `DefaultMessageTimeToLive` (1 h no emulador) deve ser revisto para produção.

**Quando revisitar**

- Se surgirem comandos que precisem de ordenação por entidade (avaliar sessões do Service Bus).

## Referências

- `src/services/loyalty/RedemptionProcessor.cs`, `OrbitPay.AppHost/AppHost.cs`
