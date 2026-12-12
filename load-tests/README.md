# Testes de carga (k6)

Um único script (`orbit-pay.js`) reproduz um dia condensado do emissor em 12 minutos:

| Tempo | Fase | Carga |
| --- | --- | --- |
| 0:00–3:00 | Tráfego médio | 4 TPS (10M/mês ≈ 3,9 TPS), mantido até o fim |
| 3:00–4:00 | Rampa | até `PEAK_TPS` (padrão 100) |
| 4:00–8:00 | Pico | `PEAK_TPS`; caos de 4:30 a 6:00 (rede com 2 s de latência) |
| 8:00–9:00 | Descida | até 4 TPS |
| 10:00–10:50 | Spike | `SPIKE_TPS` (padrão 2× o pico) |
| 10:50–12:00 | Drenagem | 4 TPS |

1% dos pedidos é reenviado com a mesma `Idempotency-Key`; a resposta precisa trazer o mesmo
`authorizationId` (threshold `orbit_idempotency_mismatches == 0`).

## Pré-requisitos

- AppHost em execução, com o `data-generator` já executado (1M clientes).
- `load-tests/data/cards.csv` gerado pelo `data-generator` (pasta fora do Git).
- k6 instalado (`winget install k6 --source winget`).

## Execução

Da raiz do repositório:

```
k6 run -e PEAK_TPS=20 -e TIME_SCALE=0.25 load-tests/orbit-pay.js
k6 run load-tests/orbit-pay.js
```

A primeira linha é o smoke (3 min). Variáveis: `BASE_URL`, `SIM_URL`, `STEADY_TPS`, `PEAK_TPS`,
`SPIKE_TPS`, `TIME_SCALE`, `CHAOS_LATENCY_MS`, `RETRY_RATE`.

Ao final, o k6 grava em `load-tests/results/` (fora do Git):

- `k6-summary.json`: métricas do lado do cliente;
- `run-script.json`: fases e eventos com horário real, no formato do `--script` do run-exporter.

E imprime os comandos de reconciliação e exportação com a janela exata do teste.

## Reconciliação

Faça a reconciliação logo depois do teste, com o mesmo AppHost em execução. As contagens comparam o SQL
com o Cosmos e o Loyalty na janela do teste; se algum recurso for recriado no meio, a comparação deixa de
valer (antes do volume de dados no emulador, um reinício apagava o extrato inteiro).

Espere as três filas do painel "Filas" do Grafana zerarem (outbox, `orbit_statements_consumer_lag` e
`orbit_loyalty_consumer_lag`) e use a janela impressa pelo k6. Entre dois testes, espere um ou dois
minutos sem tráfego: a janela começa 1 min antes do teste, e o fim do teste anterior entraria nela.

1. Conte os lançamentos no extrato (Cosmos) com o modo `count` do serviço Statements. A connection string
   do emulador está no painel do Aspire (statements → Environment → `ConnectionStrings__cosmos`) e não vai
   para o Git:

   ```
   dotnet run --project src/services/statements --no-build -- count --from <FROM> --to <TO> --connection "<cosmos>"
   ```

2. Rode `sql/reconcile.sql` com `COSMOS=<statements do passo 1>`. O script roda dentro do container do
   SQL, que já tem a senha em `MSSQL_SA_PASSWORD`, então a senha não passa pelo terminal (o comando
   completo está no cabeçalho do `.sql` e no final da execução do k6).

A saída JSON vai para `summary` no `run-script.json`:

- `transactions`: autorizações gravadas no SQL na janela;
- `duplicateCharges`: autorizações a mais do que chaves de idempotência;
- `discrepancies`: autorizações sem evento no outbox, eventos não publicados, eventos não aplicados pelo
  Loyalty e diferença entre autorizações e lançamentos no extrato;
- `negativeBalances`: contas com saldo negativo ou acima do limite.
