using System.Collections.Concurrent;
using System.Net;
using Confluent.Kafka;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using OrbitPay.Statements;

namespace OrbitPay.Authorization.IntegrationTests;

/// <summary>
/// Kafka real e Cosmos substituído: o emulador é pesado para o CI, e o que importa aqui é o que o
/// projetor grava, quando repete e quando o offset avança.
/// </summary>
[Collection("sql")]
public sealed class StatementsProjectorTests(KafkaFixture kafka)
{
    [Fact]
    public async Task Projeta_aprovacoes_e_recusas_na_particao_da_conta()
    {
        var card = NewCard();
        var approved = Guid.NewGuid();
        var declined = Guid.NewGuid();
        using var producer = kafka.NewProducer();
        await Events.PublishAsync(producer, card, Events.Json(approved, 42, card, 12.34m));
        await Events.PublishAsync(producer, card,
            Events.Json(declined, 42, card, 99m, "AuthorizationDeclined", declineReason: "INSUFFICIENT_FUNDS"));

        var cosmos = new FakeCosmos();
        await RunProjectorAsync(cosmos, NewGroup(), () => cosmos.WaitForAsync(approved, declined));

        var (entry, partition) = cosmos.Saved[approved.ToString()];
        Assert.Equal("APPROVED", entry.Status);
        Assert.Equal(12.34m, entry.Amount);
        Assert.Equal(card, entry.CardToken);
        Assert.Equal(new PartitionKey("42"), partition);

        var (refused, _) = cosmos.Saved[declined.ToString()];
        Assert.Equal("DECLINED", refused.Status);
        Assert.Equal("INSUFFICIENT_FUNDS", refused.DeclineReason);
    }

    [Fact]
    public async Task Evento_repetido_grava_no_mesmo_documento()
    {
        var card = NewCard();
        var id = Guid.NewGuid();
        var payload = Events.Json(id, 42, card, 10m);
        using var producer = kafka.NewProducer();
        await Events.PublishAsync(producer, card, payload);
        await Events.PublishAsync(producer, card, payload);

        var cosmos = new FakeCosmos();
        await RunProjectorAsync(cosmos, NewGroup(), () =>
            Eventually.AssertAsync(() => Assert.Equal(2, cosmos.Attempts.GetValueOrDefault(id.ToString()))));

        Assert.Single(cosmos.Saved.Values, s => s.Entry.CardToken == card);
    }

    [Fact]
    public async Task Falha_transitoria_do_Cosmos_e_repetida()
    {
        var card = NewCard();
        var id = Guid.NewGuid();
        using var producer = kafka.NewProducer();
        await Events.PublishAsync(producer, card, Events.Json(id, 42, card, 10m));

        var cosmos = new FakeCosmos { FailuresFor = { [id.ToString()] = 2 } };
        await RunProjectorAsync(cosmos, NewGroup(), () => cosmos.WaitForAsync(id));

        Assert.Equal(3, cosmos.Attempts[id.ToString()]);
    }

    [Fact]
    public async Task Evento_invalido_ou_que_nunca_grava_vai_para_a_DLQ_sem_prender_os_demais()
    {
        var card = NewCard();
        var poison = Guid.NewGuid();
        var next = Guid.NewGuid();
        using var producer = kafka.NewProducer();
        await Events.PublishAsync(producer, card, "isto não é JSON");
        await Events.PublishAsync(producer, card, Events.Json(Guid.NewGuid(), 42, card, 10m, version: 2));
        await Events.PublishAsync(producer, card, Events.Json(poison, 42, card, 10m));
        await Events.PublishAsync(producer, card, Events.Json(next, 42, card, 10m));

        var cosmos = new FakeCosmos { FailuresFor = { [poison.ToString()] = int.MaxValue } };
        List<ConsumeResult<string, string>> dlq = [];
        await RunProjectorAsync(cosmos, NewGroup(), async () =>
        {
            await cosmos.WaitForAsync(next);
            dlq = kafka.ReadByKey(KafkaFixture.DlqTopic, card, 3);
        });

        Assert.Equal(["CosmosException", "JsonException", "NotSupportedException"],
            dlq.Select(m => KafkaFixture.Header(m, "dlq-reason")).Order());
        Assert.All(dlq, m => Assert.Equal("statements", KafkaFixture.Header(m, "dlq-consumer")));
        Assert.Equal(3, cosmos.Attempts[poison.ToString()]);
    }

    [Fact]
    public async Task Se_o_servico_para_antes_de_gravar_o_evento_e_reprocessado_na_volta()
    {
        var card = NewCard();
        var id = Guid.NewGuid();
        var group = NewGroup();
        using var producer = kafka.NewProducer();
        await Events.PublishAsync(producer, card, Events.Json(id, 42, card, 10m));

        // 1ª execução: o Cosmos não responde e o serviço é parado no meio da gravação
        var stuck = new FakeCosmos { HangFor = id.ToString() };
        await RunProjectorAsync(stuck, group, () =>
            Eventually.AssertAsync(() => Assert.Contains(id.ToString(), stuck.Attempts.Keys)));
        Assert.DoesNotContain(id.ToString(), stuck.Saved.Keys);

        // 2ª, no mesmo grupo: o offset não avançou, então o evento volta
        var healthy = new FakeCosmos();
        await RunProjectorAsync(healthy, group, () => healthy.WaitForAsync(id));

        // 3ª: já confirmado, não volta mais; só chega o evento novo
        var later = Guid.NewGuid();
        await Events.PublishAsync(producer, card, Events.Json(later, 42, card, 10m));
        var third = new FakeCosmos();
        await RunProjectorAsync(third, group, () => third.WaitForAsync(later));
        Assert.DoesNotContain(id.ToString(), third.Attempts.Keys);
    }

    private static string NewCard() => $"tok_test_{Guid.NewGuid():N}"[..30];
    private static string NewGroup() => $"statements-{Guid.NewGuid():N}";

    private async Task RunProjectorAsync(FakeCosmos cosmos, string group, Func<Task> until)
    {
        using var consumer = kafka.NewConsumer(group);
        using var dlq = kafka.NewProducer();
        using var projector = new StatementsProjector(consumer, dlq, cosmos.Client, NullLogger<StatementsProjector>.Instance);

        await projector.StartAsync(CancellationToken.None);
        try { await until(); }
        finally { await projector.StopAsync(CancellationToken.None); }
    }

    /// <summary>Guarda os upserts em memória e falha sob encomenda, por evento.</summary>
    private sealed class FakeCosmos
    {
        public ConcurrentDictionary<string, (StatementEntry Entry, PartitionKey? Partition)> Saved { get; } = new();
        public ConcurrentDictionary<string, int> Attempts { get; } = new();
        public Dictionary<string, int> FailuresFor { get; } = [];
        public string? HangFor { get; init; }
        public CosmosClient Client { get; } = Substitute.For<CosmosClient>();

        public FakeCosmos()
        {
            var container = Substitute.For<Container>();
            container.UpsertItemAsync(Arg.Any<StatementEntry>(), Arg.Any<PartitionKey?>(),
                    Arg.Any<ItemRequestOptions>(), Arg.Any<CancellationToken>())
                .Returns(call => UpsertAsync(call.ArgAt<StatementEntry>(0), call.ArgAt<PartitionKey?>(1),
                    call.ArgAt<CancellationToken>(3)));

            var containerResponse = Substitute.For<ContainerResponse>();
            containerResponse.Container.Returns(container);

            var database = Substitute.For<Database>();
            database.CreateContainerIfNotExistsAsync(Arg.Any<ContainerProperties>(), Arg.Any<int?>(),
                    Arg.Any<RequestOptions>(), Arg.Any<CancellationToken>())
                .Returns(containerResponse);

            var databaseResponse = Substitute.For<DatabaseResponse>();
            databaseResponse.Database.Returns(database);
            Client.CreateDatabaseIfNotExistsAsync(Arg.Any<string>(), Arg.Any<int?>(),
                    Arg.Any<RequestOptions>(), Arg.Any<CancellationToken>())
                .Returns(databaseResponse);
        }

        public Task WaitForAsync(params Guid[] ids) =>
            Eventually.AssertAsync(() => Assert.All(ids, id => Assert.Contains(id.ToString(), Saved.Keys)));

        private async Task<ItemResponse<StatementEntry>> UpsertAsync(
            StatementEntry entry, PartitionKey? partition, CancellationToken ct)
        {
            var attempt = Attempts.AddOrUpdate(entry.Id, 1, (_, n) => n + 1);

            if (entry.Id == HangFor)
                await Task.Delay(Timeout.Infinite, ct);
            if (FailuresFor.TryGetValue(entry.Id, out var failures) && attempt <= failures)
                throw new CosmosException("Limite de RU/s excedido", HttpStatusCode.TooManyRequests, 0, "", 0);

            Saved[entry.Id] = (entry, partition);
            return null!;   // o projetor não usa a resposta
        }
    }
}
