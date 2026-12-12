# ADR-0013: Durabilidade adiada só na reserva da chave de idempotência

- **Status:** Aceita
- **Data:** 2026-12-11
- **Decisores:** Marcio Gadelha

## Contexto

A [ADR-0012](0012-chamada-a-rede-fora-da-transacao.md) tirou a chamada à rede de dentro da transação.
O preço foram dois commits por autorização: a reserva da chave e a transação dos efeitos. Cada commit
espera o *flush* do log de transações no disco.

No teste de carga seguinte, a latência com tráfego médio (4 TPS) subiu de ~95 ms para 400–700 ms no p99.
O trace de uma autorização mostrou o motivo: o `INSERT idempotency_keys` em autocommit levou 55 ms e os
demais comandos SQL ~2 ms cada; o restante estava no commit final, que não aparece como span. A CPU dos
containers estava abaixo de 6%: o gargalo era escrita em disco, com o SQL Server e o emulador do Cosmos
(agora com volume de dados) disputando o mesmo disco virtual do Docker Desktop.

## Decisão

O commit da **reserva** usa `DELAYED_DURABILITY = ON`: confirma em memória e grava o log em lote, sem
esperar o disco. O commit da **transação dos efeitos** (débito, autorização, outbox e resposta) continua
totalmente durável. O banco fica com `DELAYED_DURABILITY = ALLOWED`, para que só quem pede explicitamente
use o modo adiado.

Isso é seguro porque a reserva não é um fato de negócio, é um lease:

- Se o SQL Server cair antes de gravar a reserva, ela some. O passo 3 do pedido não encontra o lease e
  responde 409; o cliente repete e reserva de novo.
- A rede de cartões recebeu a mesma `Idempotency-Key`, então a repetição não gera uma segunda aprovação.
- Nada que mexe em dinheiro ou gera evento depende da reserva estar no disco.

## Alternativas consideradas

| Alternativa | Por que não foi escolhida |
| --- | --- |
| Voltar a um commit só, com a rede dentro da transação | Recria o esgotamento do pool que a ADR-0012 resolveu |
| Durabilidade adiada no banco inteiro (`FORCED`) | Um débito confirmado ao cliente poderia sumir numa queda |
| Guardar a reserva no Redis | Mais uma dependência no caminho crítico e outra consistência para reconciliar |
| Tirar o volume de dados do emulador do Cosmos | Reduz a disputa de disco só no ambiente local e volta a perder o extrato a cada reinício |

## Consequências

**Positivas**

- Uma espera de disco por autorização, como antes da ADR-0012, mantendo a rede fora da transação.
- A regra fica explícita no código e testada (a migração verifica `delayed_durability = 1`).

**Negativas e riscos**

- Quem ler o código precisa entender que a reserva pode desaparecer numa queda; o comentário no
  `AuthorizationHandler` e esta ADR registram o porquê.
- O ganho depende do disco. Em Azure SQL o flush é mais rápido que no Docker Desktop; o efeito será menor.

## Referências

- [ADR-0012](0012-chamada-a-rede-fora-da-transacao.md): chamada à rede fora da transação
- `src/migrations/DatabaseMigrator.cs` e `src/services/authorization/AuthorizationHandler.cs`
