using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;

namespace OrbitPay.Loyalty;

/// <summary>Um evento já validado, com os pontos que ele vale (0 para recusas).</summary>
public sealed record PointsEntry(Guid EventId, long AccountId, long Points);

/// <summary>
/// Aplica um lote de eventos numa única transação: um commit (e uma espera de disco) por lote, em vez de um
/// por evento (ADR-0014). A idempotência continua em processed_events, na mesma transação dos pontos.
/// </summary>
public static class LoyaltyBatch
{
    public const string ConsumerName = "loyalty";

    /// <summary>Devolve os eventIds aplicados agora; os demais do lote já tinham sido aplicados antes.</summary>
    public static async Task<IReadOnlySet<Guid>> ApplyAsync(
        SqlConnection connection, IReadOnlyCollection<PointsEntry> entries, CancellationToken ct)
    {
        if (entries.Count == 0) return new HashSet<Guid>();

        var json = JsonSerializer.Serialize(entries.Select(e => new { e.EventId, e.AccountId, e.Points }));

        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(ct);

        var applied = await connection.QueryAsync<Guid>(new CommandDefinition(
            """
            SET NOCOUNT ON;

            DECLARE @batch TABLE (event_id UNIQUEIDENTIFIER PRIMARY KEY, account_id BIGINT NOT NULL, points BIGINT NOT NULL);
            DECLARE @new TABLE (event_id UNIQUEIDENTIFIER PRIMARY KEY);

            -- Reentregas repetidas dentro do próprio lote viram uma linha só
            INSERT INTO @batch (event_id, account_id, points)
            SELECT EventId, MIN(AccountId), MIN(Points)
              FROM OPENJSON(@Events) WITH (EventId UNIQUEIDENTIFIER, AccountId BIGINT, Points BIGINT)
             GROUP BY EventId;

            -- Só entra o que ainda não foi aplicado por este consumidor
            INSERT INTO processed_events (consumer, event_id)
            OUTPUT INSERTED.event_id INTO @new (event_id)
            SELECT @Consumer, b.event_id
              FROM @batch b
             WHERE NOT EXISTS (SELECT 1 FROM processed_events p WITH (UPDLOCK, HOLDLOCK)
                                WHERE p.consumer = @Consumer AND p.event_id = b.event_id);

            -- Pontos somados por conta, só dos eventos novos
            DECLARE @sum TABLE (account_id BIGINT PRIMARY KEY, points BIGINT NOT NULL);
            INSERT INTO @sum (account_id, points)
            SELECT b.account_id, SUM(b.points)
              FROM @batch b JOIN @new n ON n.event_id = b.event_id
             WHERE b.points > 0
             GROUP BY b.account_id;

            UPDATE lp
               SET points = lp.points + s.points, updated_at = SYSUTCDATETIME()
              FROM loyalty_points lp WITH (UPDLOCK, HOLDLOCK) JOIN @sum s ON s.account_id = lp.account_id;

            INSERT INTO loyalty_points (account_id, points)
            SELECT s.account_id, s.points
              FROM @sum s
             WHERE NOT EXISTS (SELECT 1 FROM loyalty_points lp WITH (UPDLOCK, HOLDLOCK)
                                WHERE lp.account_id = s.account_id);

            SELECT event_id FROM @new;
            """,
            new { Events = json, Consumer = new DbString { Value = ConsumerName, IsAnsi = true, Length = 50 } },
            tx, cancellationToken: ct));

        await tx.CommitAsync(ct);
        return applied.ToHashSet();
    }
}
