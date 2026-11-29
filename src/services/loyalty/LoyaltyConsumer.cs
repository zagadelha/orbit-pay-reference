using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Dapper;
using Microsoft.Data.SqlClient;

namespace OrbitPay.Loyalty;

public sealed class LoyaltyConsumer(
    IConsumer<string, string> consumer,
    IProducer<string, string> dlqProducer,
    IServiceScopeFactory scopeFactory,
    ILogger<LoyaltyConsumer> logger) : BackgroundService
{
    public const string TelemetryName = "OrbitPay.Loyalty";
    private const string ConsumerName = "loyalty";
    private const string Topic = "card-transactions";
    private const string DlqTopic = "card-transactions-dlq";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly ActivitySource Source = new(TelemetryName);
    private static readonly Meter Meter = new(TelemetryName);
    private static readonly Counter<long> Processed = Meter.CreateCounter<long>("orbit.events.processed");
    private static readonly Counter<long> PointsAwarded = Meter.CreateCounter<long>("orbit.loyalty.points_awarded");

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Factory.StartNew(() => RunAsync(stoppingToken), stoppingToken,
            TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

    private async Task RunAsync(CancellationToken ct)
    {
        consumer.Subscribe(Topic);
        logger.LogInformation("Consumindo {Topic} no grupo '{Group}'.", Topic, ConsumerName);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                ConsumeResult<string, string>? result;
                try
                {
                    result = consumer.Consume(ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ConsumeException ex)
                {
                    logger.LogError(ex, "Erro ao consumir do Kafka.");
                    continue;
                }

                if (result?.Message is null) continue;

                await HandleAsync(result, ct);
                consumer.StoreOffset(result);
            }
        }
        finally
        {
            consumer.Close();
        }
    }

    private async Task HandleAsync(ConsumeResult<string, string> result, CancellationToken ct)
    {
        ActivityContext.TryParse(Header(result, "traceparent"), null, out var parent);
        using var activity = Source.StartActivity($"{Topic} process", ActivityKind.Consumer, parent);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.destination.name", Topic);
        activity?.SetTag("messaging.consumer.group.name", ConsumerName);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var evt = JsonSerializer.Deserialize<AuthorizationEvent>(result.Message.Value, Json)
                          ?? throw new JsonException("Evento vazio.");
                if (evt.Version != 1)
                    throw new NotSupportedException($"Versão de evento {evt.Version} não suportada.");

                var outcome = await ApplyAsync(evt, ct);
                Processed.Add(1, new("consumer", ConsumerName), new("result", outcome));
                return;
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                await SendToDlqAsync(result, ex, ct);
                return;
            }
            catch (Exception ex) when (attempt < 3 && ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Falha transitória ao aplicar pontos (tentativa {Attempt}).", attempt);
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await SendToDlqAsync(result, ex, ct);
                return;
            }
        }
    }

    /// <summary>Registra o evento e aplica os pontos na MESMA transação.</summary>
    private async Task<string> ApplyAsync(AuthorizationEvent evt, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var connection = scope.ServiceProvider.GetRequiredService<SqlConnection>();
        await connection.OpenAsync(ct);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(ct);

        try
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "INSERT INTO processed_events (consumer, event_id) VALUES (@Consumer, @EventId)",
                new { Consumer = new DbString { Value = ConsumerName, IsAnsi = true, Length = 50 }, evt.EventId },
                tx, cancellationToken: ct));
        }
        catch (SqlException ex) when (ex.Number is 2627 or 2601)
        {
            // Já aplicado antes: reentrega do Kafka ou reprocessamento. Ignora sem efeito.
            await tx.RollbackAsync(ct);
            return "duplicate";
        }

        var points = evt.Type == "AuthorizationApproved" ? (long)Math.Floor(evt.Amount) : 0;

        if (points > 0)
        {
            // UPDLOCK + HOLDLOCK: evita que dois eventos da mesma conta criem a linha ao mesmo tempo
            await connection.ExecuteAsync(new CommandDefinition(
                """
                UPDATE loyalty_points WITH (UPDLOCK, HOLDLOCK)
                   SET points = points + @Points, updated_at = SYSUTCDATETIME()
                 WHERE account_id = @AccountId;

                IF @@ROWCOUNT = 0
                    INSERT INTO loyalty_points (account_id, points) VALUES (@AccountId, @Points);
                """,
                new { Points = points, evt.AccountId }, tx, cancellationToken: ct));

            PointsAwarded.Add(points);
        }

        await tx.CommitAsync(ct);
        return points > 0 ? "awarded" : "skipped";
    }

    private async Task SendToDlqAsync(ConsumeResult<string, string> result, Exception ex, CancellationToken ct)
    {
        logger.LogError(ex, "Evento enviado para a DLQ (partição {Partition}, offset {Offset}).",
            result.Partition.Value, result.Offset.Value);

        var headers = result.Message.Headers ?? new Headers();
        headers.Add("dlq-reason", Encoding.UTF8.GetBytes(ex.GetType().Name));
        headers.Add("dlq-message", Encoding.UTF8.GetBytes(ex.Message));
        headers.Add("dlq-consumer", Encoding.UTF8.GetBytes(ConsumerName));

        await dlqProducer.ProduceAsync(DlqTopic, new Message<string, string>
        {
            Key = result.Message.Key,
            Value = result.Message.Value,
            Headers = headers
        }, ct);

        Processed.Add(1, new("consumer", ConsumerName), new("result", "dlq"));
    }

    private static string? Header(ConsumeResult<string, string> result, string name) =>
        result.Message.Headers?.TryGetLastBytes(name, out var bytes) == true
            ? Encoding.UTF8.GetString(bytes)
            : null;
}