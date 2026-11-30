# ADR-0002: Kafka localmente e Event Hubs no Azure, pelo mesmo cliente

- **Status:** Aceita
- **Data:** 2026-11-30
- **Decisores:** Marcio Gadelha

## Contexto

O stream de transações precisa de ordem por cartão, retenção para reprocessamento e vários grupos de
consumidores lendo o mesmo evento. O alvo no Azure é o Event Hubs. Localmente, o ambiente sobe com o
Aspire, e o emulador do Event Hubs adiciona peso e diferenças de comportamento.

## Decisão

Usar o protocolo Kafka em todos os ambientes, com o cliente `Confluent.Kafka`. Localmente, um broker
Kafka em container (com volume persistente). No Azure, o endpoint Kafka do Event Hubs (tier Standard
ou superior). Só a connection string muda entre ambientes.

O tópico `card-transactions` tem 8 partições, e a chave da mensagem é o `cardToken`, garantindo ordem
por cartão.

## Alternativas consideradas

| Alternativa | Por que não foi escolhida |
| --- | --- |
| SDK nativo do Event Hubs + emulador local | Mais um emulador pesado e um SDK sem equivalente fora do Azure |
| Kafka gerenciado (Confluent Cloud) também no Azure | Custo e um fornecedor a mais para uma PoC com orçamento pessoal |
| Service Bus Topics para os eventos | Não oferece retenção para reprocessamento nem leitura independente do histórico por grupo |

## Consequências

**Positivas**

- Código de produção e consumo idêntico entre local e nuvem.
- Portabilidade: a mesma aplicação roda em qualquer broker compatível com Kafka.

**Negativas e riscos**

- O endpoint Kafka do Event Hubs não suporta todas as APIs do Kafka (por exemplo, transações e
  compactação dependem do tier). O código não deve depender delas.
- Diferenças de limites: no Standard, cada throughput unit aceita cerca de 1 MB/s ou 1.000 eventos/s
  de entrada, e a retenção máxima é de 7 dias.
- Localmente, sem volume persistente o Kafka perde o histórico a cada reinício (incidente registrado em
  [ADR-0004](0004-outbox-transacional-e-idempotencia.md)).

**Quando revisitar**

- Se o projeto precisar de recursos Kafka não suportados pelo Event Hubs.
- Se a retenção de 7 dias se tornar insuficiente para os consumidores (avaliar Premium ou captura em Blob).

## Referências

- `OrbitPay.AppHost/AppHost.cs`, `src/services/outbox-relay`
