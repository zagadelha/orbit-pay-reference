# ADR-0008: Contratos de eventos duplicados em cada consumidor

- **Status:** Aceita (temporária)
- **Data:** 2026-11-30
- **Decisores:** Marcio Gadelha

## Contexto

O evento `AuthorizationApproved/Declined` (versão 1) é consumido por Statements e Loyalty. Cada
serviço precisa do record C# correspondente. Compartilhar uma biblioteca de contratos cria acoplamento
de deploy; não compartilhar cria duplicação.

## Decisão

Cada consumidor mantém sua própria cópia do contrato, contendo apenas os campos que usa. O envelope
carrega um campo `version`; consumidores ignoram campos desconhecidos e enviam para a DLQ versões não
suportadas.

## Alternativas consideradas

| Alternativa | Por que não foi escolhida |
| --- | --- |
| Pacote NuGet de contratos compartilhado | Toda mudança de contrato exige atualizar e publicar todos os serviços juntos |
| Schema Registry (Avro/JSON Schema) | Infraestrutura adicional prematura com apenas dois consumidores |

## Consequências

**Positivas**

- Serviços evoluem e são publicados de forma independente.
- Cada consumidor declara explicitamente o que espera do evento.

**Negativas e riscos**

- Divergência silenciosa entre produtor e consumidores se o produtor mudar um campo existente.
- Sem validação automática de compatibilidade entre versões.

**Quando revisitar**

- Com três ou mais consumidores do mesmo evento, ou na primeira mudança incompatível de contrato:
  adotar schema registry ou testes de contrato (consumer-driven contracts).

## Referências

- `src/services/statements/Models.cs`, `src/services/loyalty/AuthorizationEvent.cs`
