using System.Diagnostics;
using System.Text;
using Confluent.Kafka;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using OrbitPay.OutboxRelay;

namespace OrbitPay.Authorization.IntegrationTests;

[Collection("sql")]
public sealed class OutboxRelayTests(SqlServerFixture db, KafkaFixture kafka)
{
    [Fact]
    public async Task Publica_os_pendentes_em_ordem_por_cartao_e_marca_como_publicados()
    {
        var card = NewCard();
        var events = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        foreach (var id in events)
            await InsertAsync(id, card, payload: $$"""{"eventId":"{{id}}"}""");

        using var producer = kafka.NewProducer();
        await RunRelayAsync(producer, () => AssertPublishedAsync(events));

        var messages = kafka.ReadByKey(KafkaFixture.Topic, card, events.Length);

        Assert.Equal(events.Select(id => id.ToString()), messages.Select(m => KafkaFixture.Header(m, "event-id")));
        Assert.Single(messages.Select(m => m.Partition).Distinct());   // mesma chave, mesma partição
        Assert.All(messages, m => Assert.Equal("AuthorizationApproved", KafkaFixture.Header(m, "event-type")));
        Assert.Equal($$"""{"eventId":"{{events[0]}}"}""", messages[0].Message.Value);
    }

    [Fact]
    public async Task Propaga_o_trace_da_requisicao_no_header_e_nao_no_payload()
    {
        var card = NewCard();
        var id = Guid.NewGuid();
        var traceId = ActivityTraceId.CreateRandom().ToString();
        var parent = $"00-{traceId}-{ActivitySpanId.CreateRandom()}-01";
        await InsertAsync(id, card, traceparent: parent);

        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == OutboxRelayWorker.TelemetryName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);

        using var producer = kafka.NewProducer();
        await RunRelayAsync(producer, () => AssertPublishedAsync(id));

        var message = Assert.Single(kafka.ReadByKey(KafkaFixture.Topic, card, 1));
        var traceparent = KafkaFixture.Header(message, "traceparent");

        Assert.NotNull(traceparent);
        Assert.Contains(traceId, traceparent);      // o mesmo trace da API...
        Assert.NotEqual(parent, traceparent);       // ...a partir do span de publicação
        Assert.DoesNotContain(traceId, message.Message.Value);
    }

    [Fact]
    public async Task Nao_republica_o_que_ja_foi_publicado()
    {
        var card = NewCard();
        var published = Guid.NewGuid();
        var pending = Guid.NewGuid();
        await InsertAsync(published, card, alreadyPublished: true);
        await InsertAsync(pending, card);

        var producer = Substitute.For<IProducer<string, string>>();
        await RunRelayAsync(producer, () => AssertPublishedAsync(pending));

        var message = Assert.Single(SentTo(producer, card));
        Assert.Equal(pending.ToString(), Encoding.UTF8.GetString(message.Headers.GetLastBytes("event-id")));
    }

    [Fact]
    public async Task Com_o_broker_fora_o_evento_fica_pendente_e_e_publicado_depois()
    {
        var card = NewCard();
        var id = Guid.NewGuid();
        await InsertAsync(id, card);

        var brokerDown = true;
        var producer = Substitute.For<IProducer<string, string>>();
        producer.ProduceAsync(Arg.Any<string>(), Arg.Any<Message<string, string>>(), Arg.Any<CancellationToken>())
            .Returns(_ => Volatile.Read(ref brokerDown)
                ? Task.FromException<DeliveryResult<string, string>>(new KafkaException(ErrorCode.Local_Transport))
                : Task.FromResult(new DeliveryResult<string, string>()));

        await RunRelayAsync(producer, async () =>
        {
            // Duas tentativas: a primeira falhou por inteiro e o relay voltou a pegar o mesmo evento
            await Eventually.AssertAsync(() => Assert.True(SentTo(producer, card).Count >= 2));
            Assert.False(await IsPublishedAsync(id), "Um evento que o broker recusou não pode ser marcado como publicado.");

            Volatile.Write(ref brokerDown, false);
            await AssertPublishedAsync(id);
        });
    }

    private static string NewCard() => $"tok_test_{Guid.NewGuid():N}"[..30];

    private static List<Message<string, string>> SentTo(IProducer<string, string> producer, string card) =>
        producer.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(IProducer<string, string>.ProduceAsync))
            .Select(c => (Message<string, string>)c.GetArguments()[1]!)
            .Where(m => m.Key == card)
            .ToList();

    private async Task RunRelayAsync(IProducer<string, string> producer, Func<Task> until)
    {
        await using var services = new ServiceCollection()
            .AddScoped(_ => new SqlConnection(db.ConnectionString))
            .BuildServiceProvider();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new("ConnectionStrings:kafka", kafka.BootstrapServers)])
            .Build();

        using var relay = new OutboxRelayWorker(services.GetRequiredService<IServiceScopeFactory>(), producer,
            configuration, NullLogger<OutboxRelayWorker>.Instance);

        await relay.StartAsync(CancellationToken.None);
        try { await until(); }
        finally { await relay.StopAsync(CancellationToken.None); }
    }

    private async Task InsertAsync(Guid id, string card, string payload = "{}", string? traceparent = null,
        bool alreadyPublished = false)
    {
        await using var connection = new SqlConnection(db.ConnectionString);
        await connection.ExecuteAsync(
            """
            INSERT INTO outbox (event_id, partition_key, event_type, payload, traceparent, published_at)
            VALUES (@id, @card, 'AuthorizationApproved', @payload, @traceparent,
                    CASE WHEN @alreadyPublished = 1 THEN SYSUTCDATETIME() END)
            """,
            new { id, card, payload, traceparent, alreadyPublished });
    }

    private async Task<bool> IsPublishedAsync(Guid id)
    {
        await using var connection = new SqlConnection(db.ConnectionString);
        // READPAST não serve aqui: sem bloqueio, porque o relay segura o lock enquanto publica
        return await connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM outbox WITH (READUNCOMMITTED) WHERE event_id = @id AND published_at IS NOT NULL",
            new { id }) == 1;
    }

    private Task AssertPublishedAsync(params Guid[] ids) => Eventually.AssertAsync(async () =>
    {
        foreach (var id in ids)
            Assert.True(await IsPublishedAsync(id), $"Evento {id} ainda pendente.");
    });
}
