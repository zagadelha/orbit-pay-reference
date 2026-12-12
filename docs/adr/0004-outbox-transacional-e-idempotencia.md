# ADR-0004: Outbox transacional e idempotência ponta a ponta

- **Status:** Aceita (item 1 atualizado pela [ADR-0012](0012-chamada-a-rede-fora-da-transacao.md))
- **Data:** 2026-11-30
- **Decisores:** Marcio Gadelha

## Contexto

A autorização precisa alterar o saldo e publicar um evento. Gravar no banco e publicar no broker em
operações separadas (*dual write*) gera estados inconsistentes quando uma das duas falha. Além disso,
o app, o gateway e o Polly fazem retries, e uma mesma compra pode chegar várias vezes.

## Decisão

1. **Idempotência na entrada:** toda escrita exige o header `Idempotency-Key`. A chave é gravada na
   mesma transação da autorização. Uma repetição devolve a resposta armazenada; a mesma chave com
   corpo diferente é rejeitada (422). *Desde a ADR-0012, a chave é reservada antes da chamada à rede e
   confirmada na transação da autorização; uma repetição com a chave ainda pendente recebe 409.*
2. **Outbox:** o evento é gravado na tabela `outbox` na mesma transação SQL do débito. Um relay publica
   os eventos pendentes em lotes, usando `UPDLOCK, READPAST` e um índice filtrado nos pendentes.
3. **Consumidores idempotentes:** a entrega é *at-least-once*. Cada consumidor garante que reprocessar
   um evento não altera o resultado (ver tabela abaixo).
4. **A outbox é a fonte da verdade dos eventos.** Um consumidor novo, ou um consumidor que perdeu
   histórico, é preenchido republicando a partir da outbox.

| Consumidor | Natureza da operação | Mecanismo |
| --- | --- | --- |
| Statements | Gravar documento | Upsert com `id = eventId` |
| Loyalty | Somar pontos (não idempotente) | Tabela `processed_events` na mesma transação |
| Resgates | Debitar pontos (comando) | `redemption_id` como chave primária |

## Alternativas consideradas

| Alternativa | Por que não foi escolhida |
| --- | --- |
| Publicar no Kafka dentro da requisição | *Dual write*; a latência da autorização passa a depender do broker |
| Change Data Capture (Debezium) | Mais infraestrutura e acoplamento ao formato da tabela |
| Transações distribuídas (2PC) | Não suportadas pelo Event Hubs e com custo de disponibilidade alto |

## Consequências

**Positivas**

- Nenhum evento é perdido e nenhuma compra é cobrada duas vezes, provado por testes de integração
  (100 requisições com a mesma chave geram 1 autorização).
- Backfill seguro: em 2026-11-29, a reconciliação de pontos mostrou 135 contra 1.335 esperados porque o
  Kafka local não guardava histórico. Republicar toda a outbox corrigiu a diferença sem duplicar efeitos.

**Negativas e riscos**

- A outbox cresce continuamente e precisa de política de retenção ou arquivamento.
- Com mais de uma instância do relay, eventos do mesmo cartão podem sair fora de ordem. A PoC mantém
  uma única instância.
- O relay adiciona atraso (medido em `orbit.outbox.lag`).

**Quando revisitar**

- Ao escalar o relay horizontalmente (avaliar eleição de líder ou outbox particionada).
- Quando o volume da outbox exigir arquivamento.

## Referências

- `src/services/authorization/AuthorizationHandler.cs`, `src/services/outbox-relay`
- `docs/experiments/2026-11-29-backfill-outbox.md`
