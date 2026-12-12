-- Reconciliação depois do teste de carga.
-- Uso (da raiz do repositório, depois que o outbox, o Loyalty e o Statements drenarem).
-- COSMOS é o total de lançamentos no extrato na mesma janela, dado por:
--   dotnet run --project src/services/statements -- count --from <FROM> --to <TO> --connection "<cosmos>"
-- O script roda dentro do container do SQL, que já tem a senha em MSSQL_SA_PASSWORD; troque NOME pelo
-- nome do container:
--   docker exec -i NOME bash -c "/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P \"$MSSQL_SA_PASSWORD\"
--     -d orbitdb -C -I -h -1 -W -v FROM=2026-12-08T21:00:00Z TO=2026-12-08T21:14:00Z COSMOS=40491
--     -i /dev/stdin" < load-tests/sql/reconcile.sql
-- A saída é o objeto "summary" do run-script.json (costEur fica a preencher à mão).

SET NOCOUNT ON;

DECLARE @from DATETIME2 = CAST(REPLACE('$(FROM)', 'Z', '') AS DATETIME2);
DECLARE @to   DATETIME2 = CAST(REPLACE('$(TO)', 'Z', '') AS DATETIME2);
DECLARE @cosmos INT = $(COSMOS);

DECLARE @authorizations INT = (
    SELECT COUNT(*) FROM authorizations
     WHERE is_historical = 0 AND created_at >= @from AND created_at < @to);

-- Cada autorização nasce de uma chave de idempotência; mais autorizações que chaves = cobrança duplicada
DECLARE @keys INT = (
    SELECT COUNT(*) FROM idempotency_keys
     WHERE status_code = 200 AND created_at >= @from AND created_at < @to);

-- Cada autorização grava um evento na mesma transação (outbox)
DECLARE @events INT = (
    SELECT COUNT(*) FROM outbox WHERE created_at >= @from AND created_at < @to);

DECLARE @unpublished INT = (
    SELECT COUNT(*) FROM outbox
     WHERE created_at >= @from AND created_at < @to AND published_at IS NULL);

-- Todo evento publicado deve ter sido aplicado pelo Loyalty exatamente uma vez
DECLARE @loyaltyMissing INT = (
    SELECT COUNT(*) FROM outbox o
     WHERE o.created_at >= @from AND o.created_at < @to
       AND NOT EXISTS (SELECT 1 FROM processed_events p
                        WHERE p.consumer = 'loyalty' AND p.event_id = o.event_id));

-- Cada autorização vira um lançamento no extrato (Cosmos, upsert por eventId)
DECLARE @statementsMissing INT = ABS(@authorizations - @cosmos);

DECLARE @negative INT = (
    SELECT COUNT(*) FROM accounts WHERE available < 0 OR available > credit_limit);

SELECT
    transactions     = @authorizations,
    duplicateCharges = CASE WHEN @authorizations > @keys THEN @authorizations - @keys ELSE 0 END,
    discrepancies    = ABS(@authorizations - @events) + @unpublished + @loyaltyMissing + @statementsMissing,
    negativeBalances = @negative,
    costEur          = CAST(NULL AS DECIMAL(10, 2)),
    detail = JSON_QUERY((SELECT authorizations = @authorizations, idempotencyKeys = @keys,
                                outboxEvents = @events, unpublished = @unpublished,
                                loyaltyMissing = @loyaltyMissing, cosmosStatements = @cosmos,
                                statementsMissing = @statementsMissing
                         FOR JSON PATH, WITHOUT_ARRAY_WRAPPER))
FOR JSON PATH, WITHOUT_ARRAY_WRAPPER, INCLUDE_NULL_VALUES;
