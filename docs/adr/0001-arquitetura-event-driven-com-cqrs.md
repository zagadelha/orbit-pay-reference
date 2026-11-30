# ADR-0001: Arquitetura event-driven com CQRS

- **Status:** Aceita
- **Data:** 2026-11-30
- **Decisores:** Marcio Gadelha

## Contexto

O Orbit Pay simula um emissor de cartões de varejo com 1 milhão de clientes e 10 milhões de
transações por mês (~3,9 TPS em média), com picos previstos de 500 TPS. A autorização de uma compra
precisa responder em menos de 200 ms no p99, enquanto extrato, pontos de fidelidade e antifraude
podem acompanhar com alguns segundos de atraso. As leituras (extrato, saldo, pontos) superam as
escritas em 5 a 10 vezes.

## Decisão

Apenas a autorização é síncrona. Todo efeito posterior ao commit da autorização é propagado por
eventos e processado de forma assíncrona por consumidores independentes. O modelo de leitura do
extrato é separado do modelo de escrita (CQRS): a escrita fica no SQL do caminho crítico e a leitura
é projetada no Cosmos DB.

## Alternativas consideradas

| Alternativa | Por que não foi escolhida |
| --- | --- |
| Monólito transacional (tudo na mesma requisição) | Cada novo efeito aumenta a latência da autorização e acopla a disponibilidade de todos os módulos |
| Microsserviços com chamadas síncronas encadeadas | A latência e a falha se somam ao longo da cadeia; um consumidor lento derruba a autorização |
| Event sourcing completo | Complexidade de reconstrução de estado e de evolução de eventos desproporcional para uma PoC |

## Consequências

**Positivas**

- A autorização absorve picos sem depender da velocidade dos consumidores.
- Novos efeitos (por exemplo, notificações) entram como novos consumidores, sem tocar no caminho crítico.
- O extrato é consultado sem carga no banco transacional.

**Negativas e riscos**

- Consistência eventual: o cliente pode pagar e não ver a compra no extrato por alguns segundos. A
  interface precisa mostrar estados como "pendente".
- Todo consumidor precisa ser idempotente, porque a entrega é *at-least-once*.
- É necessária reconciliação periódica entre a fonte (SQL) e as projeções (Cosmos, pontos).

**Quando revisitar**

- Se o atraso de projeção (`orbit.statements.projection_delay`) passar de 2 s no p95 de forma recorrente.
- Se surgir um requisito de leitura forte imediatamente após a escrita que o padrão "pendente" não atenda.

## Referências

- [ADR-0004](0004-outbox-transacional-e-idempotencia.md), [ADR-0009](0009-eventos-no-kafka-e-comandos-no-service-bus.md)
