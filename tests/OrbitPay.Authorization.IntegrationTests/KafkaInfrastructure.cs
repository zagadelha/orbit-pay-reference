using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Testcontainers.Kafka;

namespace OrbitPay.Authorization.IntegrationTests;

/// <summary>Um broker Kafka real em container, com os mesmos tópicos que o relay cria.</summary>
public sealed class KafkaFixture : IAsyncLifetime
{
    public const string Topic = "card-transactions";
    public const string DlqTopic = "card-transactions-dlq";

    private readonly KafkaContainer _container = new KafkaBuilder("confluentinc/cp-kafka:7.8.0").Build();

    public string BootstrapServers { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        BootstrapServers = _container.GetBootstrapAddress();

        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = BootstrapServers }).Build();
        await admin.CreateTopicsAsync(
        [
            new TopicSpecification { Name = Topic, NumPartitions = 8, ReplicationFactor = 1 },
            new TopicSpecification { Name = DlqTopic, NumPartitions = 1, ReplicationFactor = 1 }
        ]);

        // Configuração lida pelo Loyalty no momento em que ele sobe
        Environment.SetEnvironmentVariable("ConnectionStrings__kafka", BootstrapServers);
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public IProducer<string, string> NewProducer() =>
        new ProducerBuilder<string, string>(new ProducerConfig
        {
            BootstrapServers = BootstrapServers, EnableIdempotence = true, Acks = Acks.All
        }).Build();

    /// <summary>Consumidor com a configuração de offsets dos serviços (só confirma o que foi processado).</summary>
    public IConsumer<string, string> NewConsumer(string groupId) =>
        new ConsumerBuilder<string, string>(new ConsumerConfig
        {
            BootstrapServers = BootstrapServers,
            GroupId = groupId,
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = true,
            EnableAutoOffsetStore = false
        }).Build();

    /// <summary>Lê o tópico desde o início até encontrar <paramref name="count"/> mensagens da chave (ou 30 s).</summary>
    public List<ConsumeResult<string, string>> ReadByKey(string topic, string key, int count)
    {
        using var consumer = NewConsumer($"test-{Guid.NewGuid():N}");
        consumer.Subscribe(topic);

        var found = new List<ConsumeResult<string, string>>();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (found.Count < count && DateTime.UtcNow < deadline)
            if (consumer.Consume(TimeSpan.FromMilliseconds(500)) is { Message: not null } result && result.Message.Key == key)
                found.Add(result);

        consumer.Close();
        return found;
    }

    public static string? Header(ConsumeResult<string, string> result, string name) =>
        result.Message.Headers.TryGetLastBytes(name, out var bytes) ? Encoding.UTF8.GetString(bytes) : null;
}

public static class Events
{
    /// <summary>O JSON que a Authorization grava na outbox (versão 1).</summary>
    public static string Json(Guid eventId, long accountId, string cardToken, decimal amount,
        string type = "AuthorizationApproved", int version = 1, string? declineReason = null) =>
        JsonSerializer.Serialize(new
        {
            eventId, type, version,
            occurredAt = DateTime.UtcNow,
            authorizationId = Guid.NewGuid(),
            cardToken, accountId, amount,
            currency = "EUR", merchantId = "m_test", mcc = "5411", declineReason
        });

    public static Task PublishAsync(IProducer<string, string> producer, string key, string payload) =>
        producer.ProduceAsync(KafkaFixture.Topic, new Message<string, string> { Key = key, Value = payload });
}

public static class Eventually
{
    /// <summary>Repete a verificação até passar; no fim do prazo, deixa a falha aparecer.</summary>
    public static async Task AssertAsync(Func<Task> assertion, int timeoutSeconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (true)
        {
            try
            {
                await assertion();
                return;
            }
            catch (Exception) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(200);
            }
        }
    }

    public static Task AssertAsync(Action assertion, int timeoutSeconds = 30) =>
        AssertAsync(() => { assertion(); return Task.CompletedTask; }, timeoutSeconds);
}
