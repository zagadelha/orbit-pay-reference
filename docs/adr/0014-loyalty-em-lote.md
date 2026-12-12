# ADR-0014: Loyalty aplica eventos em lote, uma transação por lote

- **Status:** Aceita
- **Data:** 2026-12-12
- **Decisores:** Marcio Gadelha

## Contexto

O Loyalty consumia um evento por vez e abria uma transação por evento: `INSERT processed_events`,
`UPDATE loyalty_points` e commit. Cada commit espera o *flush* do log no disco.

No teste de carga de 100 TPS, o Loyalty aplicou só 25 a 40 eventos por segundo e, no fim da janela, ainda
faltavam 13 071 de 40 424 eventos (`loyaltyMissing` na reconciliação). Depois que o consumidor alcançou a
fila, a mesma reconciliação deu 0: nenhum evento perdido, mas a projeção de pontos ficou minutos atrás.
Não havia métrica da fila do Loyalty, então o atraso só apareceu na reconciliação.

O Statements já tinha passado pelo mesmo problema com o Cosmos (lote e paralelismo, sem ADR própria).

## Decisão

O Loyalty lê até 500 mensagens já disponíveis e aplica o lote numa única transação, com um comando SQL:

1. os eventos do lote entram como JSON (`OPENJSON`) numa tabela temporária, sem repetidos;
2. `processed_events` recebe só os que este consumidor ainda não aplicou (`OUTPUT` devolve quais);
3. os pontos dos eventos novos são somados por conta e aplicados com `UPDLOCK, HOLDLOCK`.

O offset de cada partição só avança depois do commit do lote (*at-least-once*). Mensagens inválidas vão
para a DLQ antes do lote. Se o lote falhar três vezes, os eventos são aplicados um a um, para que um evento
problemático não leve os outros para a DLQ.

A fila do Loyalty vira métrica (`orbit.loyalty.consumer_lag`) no painel "Filas" do Grafana e no replay.

## Alternativas consideradas

| Alternativa | Por que não foi escolhida |
| --- | --- |
| Durabilidade adiada nos commits do Loyalty | Um ponto confirmado poderia sumir numa queda, e o offset já teria avançado |
| Mais instâncias do Loyalty | Divide a fila, mas cada instância continua com um commit por evento; e as 8 partições limitam a 8 instâncias |
| Processar em paralelo, uma transação por evento | Mais commits concorrentes no mesmo log e disputa de lock nas contas mais ativas |

## Consequências

**Positivas**

- Um commit por lote: o custo do disco é dividido por até 500 eventos.
- Reentregas continuam sem efeito, inclusive repetidas dentro do mesmo lote.

**Negativas e riscos**

- O trace de uma autorização não mostra mais o Loyalty como filho: o span do lote tem *links* para os
  traces das autorizações, como recomenda a convenção do OpenTelemetry para consumo em lote.
- Um lote maior segura locks de mais contas por mais tempo; a troca de pontos (Service Bus) pode esperar
  ou sofrer deadlock, e é repetida pelo retry do lote.

## Referências

- [ADR-0004](0004-outbox-transacional-e-idempotencia.md): idempotência dos consumidores
- [ADR-0013](0013-durabilidade-adiada-na-reserva-da-chave.md): custo do flush no Docker Desktop
- `src/services/loyalty/LoyaltyBatch.cs` e `tests/.../LoyaltyBatchTests.cs`
