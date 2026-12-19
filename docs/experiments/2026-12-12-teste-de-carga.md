# Experimento: teste de carga de 12 minutos, do primeiro ao oficial

[English](../en/experiments/2026-12-12-load-test.md) · **Português**

**Pergunta:** a arquitetura aguenta o perfil do emissor (média de 3,9 TPS, pico de 100 TPS, rajada de
200 TPS) com a rede de cartões falhando no meio do pico, sem cobrança duplicada nem divergência entre a
fonte (SQL) e as projeções (extrato no Cosmos e pontos no Loyalty)?

**Ambiente:** uma máquina, Docker Desktop (WSL2), 32 GB de RAM. 1 milhão de clientes e 1,3 milhão de
cartões sintéticos. Os números valem para este ambiente; a [capacidade](../capacity-planning.md) explica a
extrapolação.

**Roteiro (`load-tests/orbit-pay.js`):** 4 TPS do início ao fim; rampa até 100 TPS; 4 min de pico; caos de
90 s no pico (rede com 2 s de latência); descida; rajada de 200 TPS por 50 s. 1% dos pedidos é reenviado
com a mesma `Idempotency-Key`. Ao final, reconciliação com `load-tests/sql/reconcile.sql` e a contagem de
lançamentos no Cosmos.

## Resultado oficial (12/12, `run-20261212-2319`)

| Indicador | Resultado |
| --- | --- |
| Autorizações | 40 852 (iterações do k6 = autorizações = chaves = eventos no outbox = lançamentos no Cosmos) |
| Erros HTTP | 0 |
| Cobranças duplicadas / divergências / saldos negativos | 0 / 0 / 0 |
| Reenvios idempotentes | 433, todos com a mesma autorização |
| Mediana da autorização no pico | 74 ms (dos quais 40 ms são a rede simulada) |
| p99 no pico, fora do caos | 145–654 ms por janela de 5 s; **acima da meta de 200 ms** |
| Caos | circuito abre 10 s após a falha; 6 747 compras aprovadas em stand-in; p99 até ~2 s antes de abrir |
| Atraso do extrato | < 2 s durante todo o pico; 14,4 s na rajada de 200 TPS, recuperado em ~30 s |
| Iterações descartadas pelo k6 | 28 (rajada) |

O replay em `frontend/replay` reproduz esta execução (`run.json`).

## Como chegamos aqui: cinco execuções, quatro correções

Cada execução expôs um problema que a anterior escondia. A tabela resume; as ADRs têm o detalhe.

| Execução | O que apareceu | Correção |
| --- | --- | --- |
| 1 · 07/12 | Extrato ≥ 30 s atrás a partir de 60 TPS, sem recuperar. O Statements gravava um evento por vez no Cosmos (~60/s). Os histogramas terminavam em 2 s e 30 s: os valores reais estavam escondidos | Statements em lote e em paralelo, com bulk do Cosmos; buckets até 10 s e 10 min; fila do Kafka como métrica |
| 2 · 08/12 | Extrato resolvido no pico. Com os buckets novos, o caos mostrou p99 de 4–6 s, muito acima dos 800 ms do Polly. A autorização segurava conexão, transação e lock durante a chamada à rede e esgotava o pool. O Cosmos sem volume perdeu os dados num reinício | Rede fora da transação, com reserva da chave e lease ([ADR-0012](../adr/0012-chamada-a-rede-fora-da-transacao.md)); volume no emulador |
| 3 · 11/12 | Caos resolvido (p99 ~1,8 s), nenhuma iteração descartada. Mas a latência com 4 TPS subiu para 400–700 ms. O trace mostrou o `INSERT` da reserva em 55 ms: dois commits por pedido, cada um esperando o disco | Durabilidade adiada só na reserva ([ADR-0013](../adr/0013-durabilidade-adiada-na-reserva-da-chave.md)): reserva em 4 ms, autorização de 170 para 83 ms |
| 4 · 11/12 | Reconciliação acusou 13 071 eventos faltando no Loyalty. Nenhum perdido (zerou depois): o Loyalty fazia um commit por evento (~35/s) e não havia métrica da fila. As "4 divergências" do Cosmos eram um erro na contagem por texto da data | Loyalty em lote ([ADR-0014](../adr/0014-loyalty-em-lote.md)); fila do Loyalty no Grafana; limites com fração de segundo |
| 5 · 12/12 | Tudo fechado, imediatamente após o teste | Execução oficial |

### Antes e depois (execução 1 → execução 5)

| | Execução 1 | Execução 5 |
| --- | --- | --- |
| Atraso do extrato a 100 TPS | ≥ 30 s, sem recuperar | < 2 s |
| p99 no caos antes de o circuito abrir | 4–6 s (medido na execução 2) | ~2 s |
| Mediana no pico | 90 ms | 74 ms |
| Iterações descartadas | 388 | 28 |
| Reconciliação | SQL e Loyalty | SQL, Cosmos e Loyalty, logo após o teste |

## O que aprendemos

1. **Medir antes de otimizar, e medir sem teto.** Dois problemas (o extrato e o caos) só ficaram visíveis
   quando os histogramas passaram a cobrir a cauda longa.
2. **A reconciliação é a métrica que não mente.** Ela pegou o atraso do Loyalty, que nenhum painel mostrava,
   e o erro da própria contagem. Um zero só vale quando a verificação consegue dar não-zero.
3. **Transação aberta durante chamada externa é dívida que aparece no caos.** Com a rede normal o custo
   era invisível.
4. **Cada commit é uma espera de disco.** Separar etapas (ADR-0012) dobrou os commits; agrupar (ADR-0014)
   e relaxar a durabilidade do que não é fato de negócio (ADR-0013) devolveu o tempo.
5. **O ambiente também falha.** Uma pausa de ~10 s da máquina parou os três serviços ao mesmo tempo na
   execução 4; o p99 ainda tem picos isolados que não acompanham a carga.

## Limites e próximos passos

- O p99 de 200 ms não foi atingido a 100 TPS nesta máquina. O próximo passo é repetir o mesmo roteiro num
  SQL gerido (Azure SQL) e comparar, mantendo o ambiente efêmero da [ADR-0011](../adr/0011-ambiente-efemero-e-replay-gravado.md).
- A rajada de 200 TPS ainda atrasa o extrato em até 14 s; aceitável para uma projeção, mas é o próximo
  limite da arquitetura.
- O custo por execução ainda não foi medido.
