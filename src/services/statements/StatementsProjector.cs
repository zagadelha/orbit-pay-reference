using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Azure.Cosmos;

namespace OrbitPay.Statements;

public sealed class StatementsProjector(
    IConsumer<string, string> consumer,
    IProducer<string, string> dlqProducer,
    CosmosClient cosmos,
    ILogger<StatementsProjector> logger) : BackgroundService
{
    public const string TelemetryName = "OrbitPay.Statements";
    private const string Topic = "card-transactions";
    private const string DlqTopic = "card-transactions-dlq";
    internal const string DatabaseName = "orbit";
    internal const string ContainerName = "statements";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly ActivitySource Source = new(TelemetryName);
    private static readonly Meter Meter = new(TelemetryName);
    private static readonly Counter<long> Processed = Meter.CreateCounter<long>("orbit.events.processed");
    private static readonly Histogram<double> ProjectionDelay = Meter.CreateHistogram<double>(
        "orbit.statements.projection_delay", unit: "ms",
        description: "Tempo entre a autorização e o lançamento no extrato");

    // Lote: até MaxBatch mensagens já disponíveis, gravadas com até MaxConcurrency upserts em paralelo.
    // O upsert usa id = eventId, então a ordem dentro do lote não importa e reprocessar é seguro.
    private const int MaxBatch = 500;
    private const int MaxConcurrency = 64;

    // Mensagens no Kafka ainda não projetadas (soma das partições). Atualizado pela thread do consumidor,
    // lido pelo exportador de métricas: o consumidor do Kafka não é thread-safe, então não é chamado daqui.
    private static long _lag;

    static StatementsProjector() =>
        Meter.CreateObservableGauge("orbit.statements.consumer_lag", () => Interlocked.Read(ref _lag),
            description: "Mensagens do card-transactions ainda não projetadas no extrato");

    // Consume() é bloqueante: roda numa thread dedicada para não prender o thread pool.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Factory.StartNew(() => RunAsync(stoppingToken), stoppingToken,
            TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

    private async Task RunAsync(CancellationToken ct)
    {
        var container = await EnsureContainerAsync(ct);
        consumer.Subscribe(Topic);
        logger.LogInformation("Consumindo {Topic} no grupo 'statements'.", Topic);

        try
        {
            using var throttle = new SemaphoreSlim(MaxConcurrency);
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

                await Task.WhenAll(batch.Select(async result =>
                {
                    await throttle.WaitAsync(ct);
                    try { await HandleAsync(container, result, ct); }
                    finally { throttle.Release(); }
                }));

                // At-least-once: o offset só avança depois que o lote inteiro foi gravado (ou foi para a DLQ).
                foreach (var offset in BatchOffsets.ToStore(batch.Select(r => r.TopicPartitionOffset)))
                {
                    try
                    {
                        consumer.StoreOffset(offset);
                    }
                    catch (KafkaException ex)
                    {
                        // Partição revogada num rebalance durante o lote: o novo dono reprocessa (upsert idempotente).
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

    private async Task HandleAsync(Container container, ConsumeResult<string, string> result, CancellationToken ct)
    {
        // Continua o trace iniciado na API e passado pelo relay.
        ActivityContext.TryParse(Header(result, "traceparent"), null, out var parent);
        using var activity = Source.StartActivity($"{Topic} process", ActivityKind.Consumer, parent);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.destination.name", Topic);
        activity?.SetTag("messaging.kafka.partition", result.Partition.Value);
        activity?.SetTag("messaging.kafka.offset", result.Offset.Value);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var evt = JsonSerializer.Deserialize<AuthorizationEvent>(result.Message.Value, Json)
                          ?? throw new JsonException("Evento vazio.");
                if (evt.Version != 1)
                    throw new NotSupportedException($"Versão de evento {evt.Version} não suportada.");

                var entry = StatementEntry.From(evt);
                await container.UpsertItemAsync(entry, new PartitionKey(entry.AccountId), cancellationToken: ct);

                Processed.Add(1, new("consumer", "statements"), new("result", "ok"));
                ProjectionDelay.Record((DateTime.UtcNow - evt.OccurredAt).TotalMilliseconds);
                return;
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                // Erro permanente: repetir não adianta.
                await SendToDlqAsync(result, ex, ct);
                return;
            }
            catch (Exception ex) when (attempt < 3 && ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Falha transitória ao projetar evento (tentativa {Attempt}).", attempt);
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await SendToDlqAsync(result, ex, ct);
                return;
            }
        }
    }

    private async Task SendToDlqAsync(ConsumeResult<string, string> result, Exception ex, CancellationToken ct)
    {
        logger.LogError(ex, "Evento enviado para a DLQ (partição {Partition}, offset {Offset}).",
            result.Partition.Value, result.Offset.Value);

        var headers = result.Message.Headers ?? new Confluent.Kafka.Headers();
        headers.Add("dlq-reason", Encoding.UTF8.GetBytes(ex.GetType().Name));
        headers.Add("dlq-message", Encoding.UTF8.GetBytes(ex.Message));
        headers.Add("dlq-consumer", Encoding.UTF8.GetBytes("statements"));

        await dlqProducer.ProduceAsync(DlqTopic, new Message<string, string>
        {
            Key = result.Message.Key,
            Value = result.Message.Value,
            Headers = headers
        }, ct);

        Processed.Add(1, new("consumer", "statements"), new("result", "dlq"));
    }

    private async Task<Container> EnsureContainerAsync(CancellationToken ct)
    {
        var database = await cosmos.CreateDatabaseIfNotExistsAsync(DatabaseName, cancellationToken: ct);
        var response = await database.Database.CreateContainerIfNotExistsAsync(
            new ContainerProperties(ContainerName, "/accountId")
            {
                DefaultTimeToLive = (int)TimeSpan.FromDays(90).TotalSeconds   // extrato expira em 90 dias
            },
            cancellationToken: ct);

        return response.Container;
    }

    private static string? Header(ConsumeResult<string, string> result, string name) =>
        result.Message.Headers?.TryGetLastBytes(name, out var bytes) == true
            ? Encoding.UTF8.GetString(bytes)
            : null;
}