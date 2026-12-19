# Architecture Decision Records

[English](../en/adr/README.md) · **Português**

Registro das decisões de arquitetura do Orbit Pay. Cada ADR descreve o contexto, a decisão, as
alternativas descartadas e as consequências assumidas.

## Como criar uma nova ADR

1. Copie `0000-template.md` para `NNNN-titulo-curto.md`, com o próximo número livre.
2. Comece com status **Proposta** e abra um PR para discussão.
3. Ao fazer o merge, mude o status para **Aceita**.
4. ADRs aceitas não são reescritas. Se a decisão mudar, crie uma nova ADR e marque a antiga como
   **Substituída por ADR-XXXX**.

## Índice

| ADR | Decisão | Status |
| --- | --- | --- |
| [0001](0001-arquitetura-event-driven-com-cqrs.md) | Arquitetura event-driven com CQRS | Aceita |
| [0002](0002-kafka-api-localmente-e-event-hubs-no-azure.md) | Kafka localmente e Event Hubs no Azure, pelo mesmo cliente | Aceita |
| [0003](0003-container-apps-na-poc-e-aks-como-alvo.md) | Azure Container Apps na PoC e AKS como alvo de produção | Substituída por [0011](0011-ambiente-efemero-e-replay-gravado.md) |
| [0004](0004-outbox-transacional-e-idempotencia.md) | Outbox transacional e idempotência ponta a ponta | Aceita |
| [0005](0005-dbup-e-dapper-no-caminho-critico.md) | DbUp e Dapper no caminho crítico | Aceita |
| [0006](0006-banco-compartilhado-na-poc.md) | Banco SQL compartilhado entre serviços na PoC | Aceita (temporária) |
| [0007](0007-chaves-de-particao-por-cartao-e-por-conta.md) | Partição por cartão no stream e por conta no extrato | Aceita |
| [0008](0008-contratos-de-eventos-duplicados-por-servico.md) | Contratos de eventos duplicados em cada consumidor | Aceita (temporária) |
| [0009](0009-eventos-no-kafka-e-comandos-no-service-bus.md) | Eventos no Kafka, comandos no Service Bus | Aceita |
| [0010](0010-resiliencia-configurada-por-dependencia.md) | Resiliência configurada por dependência, com STIP | Aceita |
| [0011](0011-ambiente-efemero-e-replay-gravado.md) | Ambiente efêmero e replay gravado em vez de ambiente 24/7 | Aceita |
| [0012](0012-chamada-a-rede-fora-da-transacao.md) | Chamada à rede de cartões fora da transação SQL | Aceita |
| [0013](0013-durabilidade-adiada-na-reserva-da-chave.md) | Durabilidade adiada só na reserva da chave de idempotência | Aceita |
| [0014](0014-loyalty-em-lote.md) | Loyalty aplica eventos em lote, uma transação por lote | Aceita |
