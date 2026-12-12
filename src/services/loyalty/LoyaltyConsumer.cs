using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Data.SqlClient;

namespace OrbitPay.Loyalty;

public sealed class LoyaltyConsumer(
    IConsumer<string, string> consumer,
    IProducer<string, string> dlqProducer,
    IServiceScopeFactory scopeFactory,
    ILogger<LoyaltyConsumer> logger) : BackgroundService
{
    public const string TelemetryName = "OrbitPay.Loyalty";
    private const string ConsumerName = LoyaltyBatch.ConsumerName;
    private const string Topic = "card-transactions";
    private const string DlqTopic = "card-transactions-dlq";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly ActivitySource Source = new(TelemetryName);
    private static readonly Meter Meter = new(TelemetryName);
    private static readonly Counter<long> Processed = Meter.CreateCounter<long>("orbit.events.processed");
    private static readonly Counter<long> PointsAwarded = Meter.CreateCounter<long>("orbit.loyalty.points_awarded");

    // Lote: até MaxBatch mensagens já disponíveis, aplicadas numa transação (um commit por lote, ADR-0014)
    private const int MaxBatch = 500;

    // Mensagens no Kafka ainda não aplicadas (soma das partições). Escrito pela thread do consumidor.
    private static long _lag;

    static LoyaltyConsumer() =>
        Meter.CreateObservableGauge("orbit.loyalty.consumer_lag", () => Interlocked.Read(ref _lag),
            description: "Mensagens do card-transactions ainda não aplicadas pelo Loyalty");

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Factory.StartNew(() => RunAsync(stoppingToken), stoppingToken,
            TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

    private async Task RunAsync(CancellationToken ct)
    {
        consumer.Subscribe(Topic);
        logger.LogInformation("Consumindo {Topic} no grupo '{Group}'.", Topic, ConsumerName);

        try
        {
            var batch = new List<ConsumeResult<string, string>>(MaxBatch);

            while (!ct.IsCancellationRequested)
            {
                batch.Clear();
                try
                {
                    // Espera a primeira mensagem; depois pega só o que já chegou, sem esperar mais.
                    var first = consumer.Consume(ct);
                    if (first?.Message is not null) batch.Add(first);

                    while (batch.Count < MaxBatch && consumer.Consume(TimeSpan.Zero) is { } next)
                        if (next.Message is not null) batch.Add(next);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ConsumeException ex)
                {
                    logger.LogError(ex, "Erro ao consumir do Kafka.");
                    if (batch.Count == 0) continue;
                }

                if (batch.Count == 0) continue;

                await HandleBatchAsync(batch, ct);

                // At-least-once: o offset só avança depois que o lote foi aplicado (ou foi para a DLQ)
                foreach (var offset in BatchOffsets.ToStore(batch.Select(r => r.TopicPartitionOffset)))
                {
                    try
                    {
                        consumer.StoreOffset(offset);
                    }
                    catch (KafkaException ex)
                    {
                        // Partição revogada num rebalance durante o lote: o novo dono reaplica (idempotente)
                        logger.LogDebug(ex, "Offset de {Partition} não armazenado.", offset.TopicPartition);
                    }
                }

                UpdateLag();
            }
        }
        finally
        {
            consumer.Close();
        }
    }

    private async Task HandleBatchAsync(List<ConsumeResult<string, string>> batch, CancellationToken ct)
    {
        // Um span por lote, com link para o trace de cada autorização (convenção OTel para consumo em lote)
        var links = batch
            .Select(r => ActivityContext.TryParse(Header(r, "traceparent"), null, out var context) ? context : default)
            .Where(context => context != default)
            .Select(context => new ActivityLink(context));
        using var activity = Source.StartActivity($"{Topic} process", ActivityKind.Consumer, default(ActivityContext), links: links);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.destination.name", Topic);
        activity?.SetTag("messaging.consumer.group.name", ConsumerName);
        activity?.SetTag("messaging.batch.message_count", batch.Count);

        // Mensagens inválidas vão direto para a DLQ; não adianta tentar de novo
        var valid = new List<(ConsumeResult<string, string> Result, PointsEntry Entry)>(batch.Count);
        foreach (var result in batch)
        {
            try
            {
                valid.Add((result, ToEntry(result)));
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                await SendToDlqAsync(result, ex, ct);
            }
        }

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                var applied = await ApplyAsync(valid.Select(v => v.Entry).ToList(), ct);
                Record(valid.Select(v => v.Entry), applied);
                return;
            }
            catch (Exception ex) when (attempt < 3 && ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Falha transitória ao aplicar o lote de {Count} eventos (tentativa {Attempt}).",
                    valid.Count, attempt);
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Lote de {Count} eventos falhou; aplicando um a um.", valid.Count);
            }
        }

        // O lote falhou três vezes: um evento ruim não pode levar os outros para a DLQ
        foreach (var (result, entry) in valid)
            await HandleOneAsync(result, entry, ct);
    }

    private async Task HandleOneAsync(ConsumeResult<string, string> result, PointsEntry entry, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Record([entry], await ApplyAsync([entry], ct));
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

    private static PointsEntry ToEntry(ConsumeResult<string, string> result)
    {
        var evt = JsonSerializer.Deserialize<AuthorizationEvent>(result.Message.Value, Json)
                  ?? throw new JsonException("Evento vazio.");
        if (evt.Version != 1)
            throw new NotSupportedException($"Versão de evento {evt.Version} não suportada.");

        var points = evt.Type == "AuthorizationApproved" ? (long)Math.Floor(evt.Amount) : 0;
        return new PointsEntry(evt.EventId, evt.AccountId, points);
    }

    private async Task<IReadOnlySet<Guid>> ApplyAsync(IReadOnlyCollection<PointsEntry> entries, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var connection = scope.ServiceProvider.GetRequiredService<SqlConnection>();
        await connection.OpenAsync(ct);
        return await LoyaltyBatch.ApplyAsync(connection, entries, ct);
    }

    private static void Record(IEnumerable<PointsEntry> entries, IReadOnlySet<Guid> applied)
    {
        foreach (var entry in entries)
        {
            var outcome = !applied.Contains(entry.EventId) ? "duplicate" : entry.Points > 0 ? "awarded" : "skipped";
            Processed.Add(1, new("consumer", ConsumerName), new("result", outcome));
            if (outcome == "awarded") PointsAwarded.Add(entry.Points);
        }
    }

    private void UpdateLag()
    {
        long lag = 0;
        foreach (var partition in consumer.Assignment)
        {
            var high = consumer.GetWatermarkOffsets(partition).High;
            var position = consumer.Position(partition);
            if (high != Offset.Unset && position != Offset.Unset)
                lag += Math.Max(0, high.Value - position.Value);
        }

        Interlocked.Exchange(ref _lag, lag);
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