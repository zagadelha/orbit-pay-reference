# ADR-0007: Chave de partição por cartão no stream e por conta no extrato

- **Status:** Aceita
- **Data:** 2026-11-30
- **Decisores:** Marcio Gadelha

## Contexto

Duas escolhas de particionamento afetam ordem, distribuição de carga e custo de consulta:

- No Kafka, a chave define em que partição o evento cai e, portanto, a ordem garantida.
- No Cosmos DB, a partition key define como os documentos são distribuídos e quais consultas são baratas.

O limite de crédito pertence à **conta**, compartilhada entre titular e cartões adicionais. O roteiro
original previa `/customerId` como partition key do extrato.

## Decisão

- **Kafka:** chave = `cardToken`. Garante ordem por cartão (por exemplo, compra antes do estorno) e boa
  distribuição entre as 8 partições.
- **Cosmos (`statements`):** partition key = `/accountId`. O extrato é consultado por conta, mostrando
  titular e adicionais juntos, e o evento já carrega o `accountId`.

## Alternativas consideradas

| Alternativa | Por que não foi escolhida |
| --- | --- |
| Kafka por `accountId` | Ordem por conta, mas contas com muitos cartões concentram carga numa partição |
| Cosmos por `/customerId` | Exigiria enriquecer o evento; um cliente pode ter mais de uma conta |
| Cosmos por `/cardToken` | Consultar o extrato da conta viraria consulta entre partições |

## Consequências

**Positivas**

- Consultas de extrato atingem uma única partição lógica.
- Ordem preservada no nível em que as regras de negócio dependem dela (o cartão).

**Negativas e riscos**

- Eventos de cartões diferentes da mesma conta podem ser processados em paralelo e fora de ordem
  entre si. Consumidores que agregam por conta (Loyalty) precisam de controle de concorrência
  (`UPDLOCK, HOLDLOCK` no upsert de pontos).
- Contas corporativas com volume muito alto podem gerar partição quente no Cosmos.

**Quando revisitar**

- Se as métricas do Cosmos mostrarem erros 429 concentrados em poucas partições (avaliar chave hierárquica).

## Referências

- `src/services/statements/StatementsProjector.cs`, `src/services/loyalty/LoyaltyConsumer.cs`
