# ADR-0012: Chamada à rede de cartões fora da transação SQL

- **Status:** Aceita
- **Data:** 2026-12-11
- **Decisores:** Marcio Gadelha

## Contexto

A autorização abria uma transação, reservava a `Idempotency-Key`, lia o cartão, **chamava a rede de
cartões** e só então debitava o saldo, gravava a autorização e o outbox e fazia commit. A chamada à rede
tem orçamento de até 800 ms no Polly ([ADR-0010](0010-resiliencia-configurada-por-dependencia.md)).

No teste de carga com caos (100 TPS, rede com 2 s de latência), o p99 da autorização chegou a 3,9 s,
6 s e 4,1 s, muito acima dos 800 ms do Polly. O tempo extra era fila: cada pedido segurava uma conexão,
uma transação e o lock da chave por quase 1 s. A 100 TPS são 80 a 100 conexões ocupadas ao mesmo tempo,
o limite padrão do pool do SqlClient. A latência só caía quando o circuit breaker abria e a chamada
passava a falhar na hora. Até a versão anterior das métricas, o histograma terminava em 2 s e escondia o
problema.

## Decisão

Nenhuma transação ou conexão fica aberta durante uma chamada externa. A autorização passa a ter três
passos:

1. **Reserva:** grava a chave com `status_code NULL` (pendente) em autocommit e lê o cartão. O
   `created_at` devolvido é o *lease* de quem reservou.
2. **Rede de cartões:** a conexão volta ao pool durante a chamada.
3. **Efeitos:** uma transação curta confirma que a reserva ainda é deste pedido (`created_at = lease`),
   faz o `UPDATE` condicional do saldo, grava a autorização, o outbox e a resposta da chave.

Regras que acompanham a decisão:

- Um reenvio que chega com a chave pendente recebe **409 "em processamento"**, como a API do Stripe.
  Antes ele ficava bloqueado no lock até a primeira terminar.
- Se o pedido falha antes do commit (erro, cancelamento), a reserva é apagada para o cliente poder
  repetir.
- Se o processo cai entre a reserva e o commit, a reserva pendente pode ser retomada por um reenvio com
  o **mesmo corpo** depois de 30 s. O passo 3 do pedido original verifica o lease e desiste se a reserva
  foi retomada, então só um dos dois grava o débito.
- A rede de cartões recebe a mesma `Idempotency-Key`; um pedido retomado não gera segunda aprovação lá.

## Alternativas consideradas

| Alternativa | Por que não foi escolhida |
| --- | --- |
| Aumentar o pool (`Max Pool Size`) | Move a fila para o SQL Server: mais sessões com locks abertos e mais memória, e o limite volta em outra carga |
| Reduzir o timeout do Polly | Diminui o tempo preso, não o problema; e aumenta recusas falsas com a rede apenas lenta |
| Saga com estado da autorização (PENDING → APPROVED) | Correta em escala maior, mas exige uma tabela de estado e um compensador; a reserva com lease resolve com o esquema atual |

## Consequências

**Positivas**

- A conexão fica ocupada só pelos milissegundos do SQL; a latência da rede não esgota mais o pool.
- O lock da chave de idempotência também não atravessa a chamada externa.
- O teste `Com_a_rede_lenta_a_conexao_volta_ao_pool_durante_a_chamada` garante a regra com um pool de
  uma conexão.

**Negativas e riscos**

- O cliente precisa tratar 409 como "tente de novo". Reenvios concorrentes com a mesma chave, que antes
  esperavam e recebiam 200, agora podem receber 409.
- Uma reserva abandonada bloqueia a chave por 30 s.
- O lease depende da igualdade de `created_at` em `DATETIME2`; o parâmetro é enviado como `DATETIME2`
  (o padrão do Dapper, `DATETIME`, arredondaria e nunca seria igual).

## Referências

- [ADR-0004](0004-outbox-transacional-e-idempotencia.md): outbox e idempotência
- [ADR-0010](0010-resiliencia-configurada-por-dependencia.md): orçamento do Polly e STIP
- `src/services/authorization/AuthorizationHandler.cs`
- `docs/experiments/` e `load-tests/`: execuções antes e depois
