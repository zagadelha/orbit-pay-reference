# Experimento: deadlock causado por parâmetros NVARCHAR

[English](../en/experiments/2026-12-19-nvarchar-deadlock.md) · **Português**

> **Reconstrução.** O problema foi encontrado e corrigido em 26/11/2026 (commit `f290d49`), mas as anotações
> da época não foram guardadas. Este documento reproduz o defeito a partir do código anterior à correção.
> Todos os números foram medidos em 19/12/2026.

**Pergunta:** por que compras simultâneas, com chaves de idempotência diferentes, entravam em deadlock?

**Ambiente:** SQL Server 2022 (16.0.4325.4) em container, collation padrão `SQL_Latin1_General_CP1_CI_AS`,
na mesma máquina dos outros experimentos.

## Causa

O Dapper envia `string` do C# como `NVARCHAR`. A coluna `idempotency_key` é `VARCHAR(100)`. Como `NVARCHAR`
tem precedência, o SQL Server converte **a coluna**, linha por linha (`CONVERT_IMPLICIT`). Com esta
collation, ele deixa de usar a busca no índice e lê a tabela inteira.

Na época, a autorização fazia tudo numa só transação:

1. `INSERT` da chave, que mantém um lock exclusivo na linha nova;
2. chamada à rede de cartões, de cerca de 40 ms;
3. `UPDATE ... WHERE idempotency_key = @Key`, que grava a resposta.

Sozinha, a varredura do passo 3 só era lenta. Com concorrência, ela precisava passar pelas linhas que as
outras transações tinham acabado de inserir e ainda seguravam. Cada uma esperava pelas outras: deadlock.

## Medições

Uma tabela `idempotency_keys` com 100 mil linhas e os mesmos comandos, mudando só o tipo do parâmetro:

| | `NVARCHAR` (antes) | `VARCHAR` (depois) |
| --- | --- | --- |
| Plano do `UPDATE` | Varredura do índice clusterizado | Busca direta pela chave |
| `CONVERT_IMPLICIT` na coluna | Sim | Não |
| Leituras lógicas por `UPDATE` | 6 296 | 3 |
| `SELECT` pela chave, em média | 24–26 ms | cerca de 1 ms |
| 500 transações, 50 por vez | **10 confirmadas, 490 deadlocks** | **500 confirmadas, 0 deadlocks** |
| Tempo total das 500 | 67 s | 1,1–1,3 s |

O teste foi feito duas vezes, com as mesmas contagens. Em cada rodada de 50 transações `NVARCHAR`, só uma
sobreviveu. As transações não são repetidas depois do deadlock, e as 50 começam juntas: é um cenário de
pior caso, não uma previsão da taxa de erro em produção.

No código do projeto, o teste `Duzentas_compras_paralelas_nunca_deixam_o_saldo_negativo` mostra o mesmo:

| `AuthorizationHandler` | Resultado |
| --- | --- |
| Antes do commit `f290d49` | Falha com o erro 1205 (deadlock) |
| Com o commit `f290d49` | Passa |

## Correção

Parâmetros para colunas `VARCHAR` usam `DbString` com `IsAnsi = true` e o tamanho da coluna:

```csharp
private static DbString Ansi(string value, int length) =>
    new() { Value = value, IsAnsi = true, Length = length };
```

A regra está na [ADR-0005](../adr/0005-dbup-e-dapper-no-caminho-critico.md). Mais tarde, a
[ADR-0012](../adr/0012-chamada-a-rede-fora-da-transacao.md) tirou a chamada à rede da transação, o que
também reduziu o tempo em que esses locks ficam presos.

## O que aprendemos

1. **Com pouco volume, o defeito não aparece.** A consulta devolve o resultado certo; só o plano e a
   concorrência mostram o problema.
2. **Uma varredura dentro de uma transação não é só lenta.** Ela disputa locks com linhas que não lhe
   interessam.
3. **O teste de concorrência com um SQL Server real pega o defeito.** Um banco em memória não
   reproduz nem a conversão nem os locks.

## Como reproduzir

Com o Docker em execução, na raiz do repositório:

```bash
git worktree add --detach ../orbit-deadlock f290d49
cd ../orbit-deadlock
git show f290d49^:src/services/authorization/AuthorizationHandler.cs > src/services/authorization/AuthorizationHandler.cs
dotnet test tests/OrbitPay.Authorization.IntegrationTests   # falha com deadlock

git checkout -- src
dotnet test tests/OrbitPay.Authorization.IntegrationTests   # passa
```
