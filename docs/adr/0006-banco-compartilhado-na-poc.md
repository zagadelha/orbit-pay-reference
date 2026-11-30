# ADR-0006: Banco SQL compartilhado entre serviços na PoC

- **Status:** Aceita (temporária)
- **Data:** 2026-11-30
- **Decisores:** Marcio Gadelha

## Contexto

Em microsserviços, cada serviço deveria ser dono dos próprios dados. Na PoC, porém, manter um Azure
SQL por serviço multiplicaria o custo mensal sem acrescentar valor à demonstração.

## Decisão

Authorization, Loyalty e o relay usam o mesmo banco `orbitdb`, com fronteiras lógicas:

- Cada serviço só lê e escreve as próprias tabelas
  (Authorization: `accounts`, `cards`, `authorizations`, `idempotency_keys`, `outbox`;
  Loyalty: `loyalty_points`, `processed_events`, `loyalty_redemptions`).
- Nenhum serviço consulta tabelas de outro. A comunicação entre eles é sempre por eventos ou comandos.

## Alternativas consideradas

| Alternativa | Por que não foi escolhida |
| --- | --- |
| Um banco por serviço | Custo multiplicado no Azure para uma PoC individual |
| Schemas separados no mesmo banco | Boa evolução futura; adiada para não complicar migrations e permissões agora |

## Consequências

**Positivas**

- Custo e operação mínimos.

**Negativas e riscos**

- Risco de acoplamento acidental por consultas diretas entre tabelas de serviços diferentes.
- Contenção compartilhada: uma carga pesada de um serviço afeta os outros.
- A reconciliação faz `JOIN` entre tabelas de serviços diferentes; isso é aceitável apenas como ferramenta
  operacional, não como lógica de negócio.

**Quando revisitar**

- Antes de qualquer uso além da PoC: separar em schemas com usuários próprios, e depois em bancos.

## Referências

- `src/migrations/Scripts`
