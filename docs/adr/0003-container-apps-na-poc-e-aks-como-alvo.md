# ADR-0003: Azure Container Apps na PoC e AKS como alvo de produção

- **Status:** Substituída por [ADR-0011](0011-ambiente-efemero-e-replay-gravado.md)
- **Data:** 2026-11-30
- **Decisores:** Marcio Gadelha

## Contexto

A PoC precisa ficar no ar 24/7 com orçamento pessoal, escalar consumidores pelo lag do Kafka e ser
publicada a partir do AppHost do Aspire. Um ambiente bancário de produção, com várias equipes e
requisitos de rede e conformidade, normalmente roda em AKS.

## Decisão

Publicar a PoC em Azure Container Apps, gerado pelo `azd` a partir do AppHost. A Authorization roda
com mínimo de 1 réplica (sem cold start). Os consumidores escalam com o scaler KEDA de Kafka, baseado
no lag. O AKS fica documentado como alvo de produção.

## Alternativas consideradas

| Alternativa | Por que não foi escolhida |
| --- | --- |
| AKS desde a PoC | Custo fixo do cluster e operação (upgrades, ingress, nós) desproporcionais para um projeto individual |
| App Service | Não oferece escala por lag de fila/stream de forma nativa |
| Azure Functions | Modelo de execução diferente do resto dos serviços; dificulta consumidores de longa duração |

## Consequências

**Positivas**

- Deploy direto do Aspire, com KEDA e Managed Identity sem gerenciar cluster.
- Custo proporcional ao uso, com escala até zero para jobs e consumidores ociosos.

**Negativas e riscos**

- Menos controle de rede e de tuning que o AKS (por exemplo, políticas de rede avançadas e sidecars próprios).
- A migração para AKS exigirá manifests Helm, que hoje não existem.

**Quando revisitar**

- Ao precisar de private endpoints e isolamento de rede completo, ou de várias equipes publicando no mesmo ambiente.

## Referências

- Roteiro técnico, Etapa 6
