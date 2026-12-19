using System.Data;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using System.Diagnostics.Metrics;

namespace OrbitPay.Authorization;

public sealed class AuthorizationHandler(SqlConnection connection, NetworkClient network)
{
    public const string TelemetryName = "OrbitPay.Authorization";
    private const decimal StandInLimit = 50m;

    private static readonly Meter Meter = new(TelemetryName);
    private static readonly Counter<long> Authorizations = Meter.CreateCounter<long>("orbit.authorizations");
    private static readonly Counter<long> StandInApprovals = Meter.CreateCounter<long>("orbit.stip.approvals");
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>(
        "orbit.authorization.duration", unit: "ms", description: "Duração da autorização, do pedido à resposta");
    
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IResult> HandleAsync(string idempotencyKey, AuthorizationRequest request, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            return await AuthorizeAsync(idempotencyKey, request, ct);
        }
        finally
        {
            Duration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private async Task<IResult> AuthorizeAsync(string idempotencyKey, AuthorizationRequest request, CancellationToken ct)
    {
        var requestHash = SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request, Json)));
        var key = Ansi(idempotencyKey, 100);

        // A chamada à rede de cartões fica FORA de qualquer transação (ADR-0012). Segurar uma conexão e o
        // lock da chave durante até 800 ms esgotava o pool do SqlClient quando a rede ficava lenta.
        //
        // 1. Reserva da chave: grava a chave PENDENTE (status_code NULL) e confirma na hora. Um reenvio
        //    concorrente vê a chave pendente e recebe 409; created_at vira o "lease" de quem a reservou.
        //    O commit da reserva usa durabilidade adiada (ADR-0013): não espera o flush do log. Perder a
        //    reserva numa queda do SQL equivale a nunca ter reservado; o passo 3 confere o lease e o
        //    cliente repete. Só o commit do passo 3, que debita o saldo, espera o disco.
        await connection.OpenAsync(ct);

        DateTime lease;
        try
        {
            lease = await connection.QuerySingleAsync<DateTime>(new CommandDefinition(
                """
                BEGIN TRANSACTION;
                INSERT INTO idempotency_keys (idempotency_key, request_hash, expires_at)
                OUTPUT INSERTED.created_at
                VALUES (@Key, @Hash, DATEADD(HOUR, 24, SYSUTCDATETIME()));
                COMMIT TRANSACTION WITH (DELAYED_DURABILITY = ON);
                """,
                new { Key = key, Hash = requestHash }, cancellationToken: ct));
        }
        catch (SqlException ex) when (ex.Number is 2627 or 2601)
        {
            // A violação de chave encerra só o INSERT; garante que a transação do lote não ficou aberta
            await connection.ExecuteAsync(new CommandDefinition(
                "IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;", cancellationToken: ct));

            // Chave já existe: resposta gravada, pedido em andamento, ou reserva abandonada por um processo
            // que caiu. Só esta última pode ser retomada, e só com o mesmo corpo.
            if (await TryTakeOverAsync(key, requestHash, ct) is not { } taken)
                return await ReplayAsync(idempotencyKey, requestHash, ct);

            lease = taken;
        }

        var committed = false;
        try
        {
            var card = await connection.QuerySingleOrDefaultAsync<CardRow>(new CommandDefinition(
                "SELECT account_id AS AccountId, status AS Status FROM cards WHERE card_token = @CardToken",
                new { CardToken = Ansi(request.CardToken, 40) }, cancellationToken: ct));

            // 2. Rede de cartões, com a conexão devolvida ao pool durante a chamada
            NetworkDecision? decision = null;
            if (card is { Status: "ACTIVE" })
            {
                await connection.CloseAsync();
                decision = await network.AuthorizeAsync(idempotencyKey, request, ct);
                await connection.OpenAsync(ct);
            }

            // 3. Efeitos numa única transação curta: saldo, autorização, outbox e resposta da chave
            await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

            // 3a. Confirma que a reserva ainda é deste pedido (não foi retomada por outro depois de expirar)
            var owned = await connection.ExecuteAsync(new CommandDefinition(
                """
                UPDATE idempotency_keys SET status_code = 102
                 WHERE idempotency_key = @Key AND status_code IS NULL AND created_at = @Lease
                """,
                KeyAndLease(key, lease), tx, cancellationToken: ct));

            if (owned == 0)
            {
                await tx.RollbackAsync(ct);
                committed = true;   // a chave pertence a outro pedido: não é nossa para liberar
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                                       title: "Requisição com esta chave ainda em processamento. Tente novamente.");
            }

            string status;
            string? declineReason = null;
            var standIn = false;
            var accountId = card?.AccountId ?? 0;

            // 3b. Decisão e débito condicional e atômico
            if (card is null)
            {
                status = "DECLINED"; declineReason = "CARD_NOT_FOUND";
            }
            else if (card.Status != "ACTIVE")
            {
                status = "DECLINED"; declineReason = "CARD_BLOCKED";
            }
            else if (decision == NetworkDecision.Declined)
            {
                status = "DECLINED"; declineReason = "NETWORK_DECLINED";
            }
            else if (decision == NetworkDecision.Unavailable && request.Amount >= StandInLimit)
            {
                status = "DECLINED"; declineReason = "NETWORK_UNAVAILABLE";
            }
            else
            {
                // Aprovada pela rede, ou pelo STIP quando a rede está fora e o valor é baixo
                standIn = decision == NetworkDecision.Unavailable;

                var rows = await connection.ExecuteAsync(new CommandDefinition(
                    """
                    UPDATE accounts
                       SET available = available - @Amount, updated_at = SYSUTCDATETIME()
                     WHERE account_id = @AccountId AND available >= @Amount
                    """,
                    new { request.Amount, AccountId = accountId }, tx, cancellationToken: ct));

                (status, declineReason) = rows == 1 ? ("APPROVED", null) : ("DECLINED", "INSUFFICIENT_FUNDS");
                if (status == "DECLINED") standIn = false;
            }

            // 3c. Registro da autorização (aprovadas e recusadas)
            var auth = await connection.QuerySingleAsync<AuthRow>(new CommandDefinition(
                """
                INSERT INTO authorizations (card_token, account_id, amount, currency, merchant_id, mcc, status, decline_reason, stand_in)
                OUTPUT INSERTED.authorization_id AS AuthorizationId, INSERTED.created_at AS CreatedAt
                VALUES (@CardToken, @AccountId, @Amount, @Currency, @MerchantId, @Mcc, @Status, @DeclineReason, @StandIn)
                """,
                new { request.CardToken, AccountId = accountId, request.Amount, request.Currency,
                      request.MerchantId, request.Mcc, Status = status, DeclineReason = declineReason, StandIn = standIn },
                tx, cancellationToken: ct));

            var response = new AuthorizationResponse(auth.AuthorizationId, status, declineReason,
                                                     request.Amount, request.Currency, auth.CreatedAt);
            var responseJson = JsonSerializer.Serialize(response, Json);

            // 3d. Evento na outbox, na MESMA transação
            var evt = new
            {
                eventId = Guid.NewGuid(),
                type = status == "APPROVED" ? "AuthorizationApproved" : "AuthorizationDeclined",
                version = 1,
                occurredAt = auth.CreatedAt,
                authorizationId = auth.AuthorizationId,
                cardToken = request.CardToken,
                accountId,
                amount = request.Amount,
                currency = request.Currency,
                merchantId = request.MerchantId,
                mcc = request.Mcc,
                declineReason,
                standIn
            };

            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO outbox (event_id, partition_key, event_type, payload, traceparent)
                VALUES (@EventId, @PartitionKey, @EventType, @Payload, @TraceParent)
                """,
                new { EventId = evt.eventId, PartitionKey = request.CardToken, EventType = evt.type,
                      Payload = JsonSerializer.Serialize(evt, Json), TraceParent = Activity.Current?.Id },
                tx, cancellationToken: ct));

            // 3e. Guarda a resposta para reenvios com a mesma chave
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE idempotency_keys SET status_code = 200, response_body = @Body WHERE idempotency_key = @Key",
                new { Body = responseJson, Key = Ansi(idempotencyKey, 100) }, tx, cancellationToken: ct));

            await tx.CommitAsync(ct);
            committed = true;

            Authorizations.Add(1, new KeyValuePair<string, object?>("result", status),
                                  new KeyValuePair<string, object?>("reason", declineReason ?? "none"));
            if (standIn) StandInApprovals.Add(1);

            return Results.Text(responseJson, "application/json", Encoding.UTF8, StatusCodes.Status200OK);
        }
        finally
        {
            // Falhou antes do commit (erro, cancelamento): libera a reserva para o cliente poder repetir
            if (!committed) await ReleaseAsync(key, lease);
        }
    }

    /// <summary>Retoma uma reserva pendente há mais de 30 s, com o mesmo corpo. Devolve o novo lease.</summary>
    private async Task<DateTime?> TryTakeOverAsync(DbString key, byte[] requestHash, CancellationToken ct) =>
        await connection.QuerySingleOrDefaultAsync<DateTime?>(new CommandDefinition(
            """
            UPDATE idempotency_keys
               SET created_at = SYSUTCDATETIME(), expires_at = DATEADD(HOUR, 24, SYSUTCDATETIME())
            OUTPUT INSERTED.created_at
             WHERE idempotency_key = @Key AND status_code IS NULL AND request_hash = @Hash
               AND created_at < DATEADD(SECOND, -30, SYSUTCDATETIME())
            """,
            new { Key = key, Hash = requestHash }, cancellationToken: ct));

    private async Task ReleaseAsync(DbString key, DateTime lease)
    {
        try
        {
            if (connection.State != ConnectionState.Open) await connection.OpenAsync(CancellationToken.None);
            await connection.ExecuteAsync(new CommandDefinition(
                "DELETE FROM idempotency_keys WHERE idempotency_key = @Key AND status_code IS NULL AND created_at = @Lease",
                KeyAndLease(key, lease), cancellationToken: CancellationToken.None));
        }
        catch (Exception)
        {
            // Melhor esforço: se nem isto funcionar, a reserva pode ser retomada depois de 30 s
        }
    }

    private async Task<IResult> ReplayAsync(string key, byte[] requestHash, CancellationToken ct)
    {
        var row = await connection.QuerySingleOrDefaultAsync<IdempotencyRow>(new CommandDefinition(
            """
            SELECT request_hash AS RequestHash, status_code AS StatusCode, response_body AS ResponseBody
              FROM idempotency_keys WHERE idempotency_key = @Key
            """,
            new { Key = Ansi(key, 100) }, cancellationToken: ct));

        if (row is null || row.StatusCode is null)
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                                   title: "Requisição com esta chave ainda em processamento. Tente novamente.");

        if (!row.RequestHash.AsSpan().SequenceEqual(requestHash))
            return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity,
                                   title: "Idempotency-Key reutilizada com um corpo diferente.");

        return Results.Text(row.ResponseBody!, "application/json", Encoding.UTF8, row.StatusCode.Value);
    }

    // O lease é comparado por igualdade com uma coluna DATETIME2: o parâmetro precisa ser DATETIME2,
    // não o DATETIME que o Dapper usa por padrão (que arredonda para 3 ms e nunca seria igual).
    private static DynamicParameters KeyAndLease(DbString key, DateTime lease)
    {
        var parameters = new DynamicParameters();
        parameters.Add("Key", key);
        parameters.Add("Lease", lease, DbType.DateTime2);
        return parameters;
    }

    // Parâmetros para colunas VARCHAR: evita conversão implícita, varredura e deadlock.
    private static DbString Ansi(string value, int length) =>
        new() { Value = value, IsAnsi = true, Length = length };

    private sealed record CardRow(long AccountId, string Status);
    private sealed record AuthRow(Guid AuthorizationId, DateTime CreatedAt);
    private sealed record IdempotencyRow(byte[] RequestHash, int? StatusCode, string? ResponseBody);
}