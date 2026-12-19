using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OrbitPay.Loyalty;

namespace OrbitPay.Authorization.IntegrationTests;

/// <summary>O serviço Loyalty inteiro, com SQL Server e Kafka reais; só a fila do Service Bus é em memória.</summary>
[Collection("sql")]
public sealed class LoyaltyServiceTests(SqlServerFixture db, KafkaFixture kafka)
{
    [Fact]
    public async Task Compra_aprovada_vale_um_ponto_por_euro_uma_unica_vez()
    {
        var account = NewAccount();
        var card = NewCard();
        var approved = Events.Json(Guid.NewGuid(), account, card, 25.90m);
        using var producer = kafka.NewProducer();
        await Events.PublishAsync(producer, card, approved);
        await Events.PublishAsync(producer, card, approved);   // reentrega
        await Events.PublishAsync(producer, card, Events.Json(Guid.NewGuid(), account, card, 500m, "AuthorizationDeclined"));
        await Events.PublishAsync(producer, card, Events.Json(Guid.NewGuid(), account, card, 10m));   // o último da partição

        await using var factory = new LoyaltyFactory();
        var client = factory.CreateClient();

        await Eventually.AssertAsync(async () => Assert.Equal(35, await PointsAsync(client, account)));
    }

    [Fact]
    public async Task Evento_invalido_vai_para_a_DLQ_e_os_seguintes_sao_aplicados()
    {
        var account = NewAccount();
        var card = NewCard();
        using var producer = kafka.NewProducer();
        await Events.PublishAsync(producer, card, "isto não é JSON");
        await Events.PublishAsync(producer, card, Events.Json(Guid.NewGuid(), account, card, 10m, version: 2));
        await Events.PublishAsync(producer, card, Events.Json(Guid.NewGuid(), account, card, 7m));

        await using var factory = new LoyaltyFactory();
        var client = factory.CreateClient();

        await Eventually.AssertAsync(async () => Assert.Equal(7, await PointsAsync(client, account)));

        var dlq = kafka.ReadByKey(KafkaFixture.DlqTopic, card, 2);
        Assert.Equal(["JsonException", "NotSupportedException"],
            dlq.Select(m => KafkaFixture.Header(m, "dlq-reason")).Order());
        Assert.All(dlq, m => Assert.Equal("loyalty", KafkaFixture.Header(m, "dlq-consumer")));
    }

    [Fact]
    public async Task Resgate_repetido_com_a_mesma_chave_debita_uma_vez()
    {
        var account = NewAccount();
        await GivePointsAsync(account, 150);
        await using var factory = new LoyaltyFactory();
        var client = factory.CreateClient();

        // A fila de teste não detecta duplicatas: quem segura o segundo débito é o próprio serviço
        var first = await RedeemAsync(client, account, "resgate-1", 100);
        var second = await RedeemAsync(client, account, "resgate-1", 100);

        Assert.Equal(first, second);
        Assert.Equal(2, factory.Bus.Completed);   // a duplicata também é confirmada, senão voltaria para sempre
        Assert.Equal("COMPLETED", (await StatusAsync(client, account, first)).Status);
        Assert.Equal(50, await PointsAsync(client, account));
    }

    [Fact]
    public async Task Resgate_acima_do_saldo_e_rejeitado_sem_debito()
    {
        var account = NewAccount();
        await GivePointsAsync(account, 30);
        await using var factory = new LoyaltyFactory();
        var client = factory.CreateClient();

        var id = await RedeemAsync(client, account, "resgate-1", 31);

        Assert.Equal(("REJECTED", "INSUFFICIENT_POINTS"), await StatusAsync(client, account, id));
        Assert.Equal(30, await PointsAsync(client, account));
    }

    [Fact]
    public async Task Comando_malformado_vai_direto_para_a_DLQ_da_fila()
    {
        await using var factory = new LoyaltyFactory();
        factory.CreateClient();

        await factory.Bus.DeliverAsync(new ServiceBusMessage("isto não é JSON"));
        await factory.Bus.DeliverAsync(new ServiceBusMessage(
            BinaryData.FromObjectAsJson(new RedeemPointsCommand(Guid.NewGuid(), AccountId: 1, Points: 0))));

        Assert.Equal(["InvalidCommand", "InvalidCommand"], factory.Bus.DeadLettered);
        Assert.Equal(0, factory.Bus.Completed);
    }

    [Theory]
    [InlineData(null, 10)]          // sem Idempotency-Key
    [InlineData("resgate-1", 0)]
    [InlineData("resgate-1", -5)]
    public async Task Pedido_de_resgate_invalido_recebe_400(string? key, long points)
    {
        await using var factory = new LoyaltyFactory();

        var response = await PostRedemptionAsync(factory.CreateClient(), NewAccount(), key, points);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Resgate_ainda_na_fila_aparece_como_PENDING()
    {
        await using var factory = new LoyaltyFactory();

        var (status, _) = await StatusAsync(factory.CreateClient(), NewAccount(), Guid.NewGuid());

        Assert.Equal("PENDING", status);
    }

    private static string NewCard() => $"tok_test_{Guid.NewGuid():N}"[..30];
    private static long NewAccount() => Random.Shared.NextInt64(1_000_000, long.MaxValue);

    private async Task GivePointsAsync(long account, long points)
    {
        await using var connection = new SqlConnection(db.ConnectionString);
        await connection.ExecuteAsync(
            "INSERT INTO loyalty_points (account_id, points) VALUES (@account, @points)", new { account, points });
    }

    private static async Task<long> PointsAsync(HttpClient client, long account) =>
        (await client.GetFromJsonAsync<JsonElement>($"/v1/loyalty/{account}")).GetProperty("points").GetInt64();

    private static async Task<(string? Status, string? Reason)> StatusAsync(HttpClient client, long account, Guid id)
    {
        var body = await client.GetFromJsonAsync<JsonElement>($"/v1/loyalty/{account}/redemptions/{id}");
        return (body.GetProperty("status").GetString(),
                body.TryGetProperty("reason", out var reason) ? reason.GetString() : null);
    }

    private static Task<HttpResponseMessage> PostRedemptionAsync(HttpClient client, long account, string? key, long points)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/loyalty/{account}/redemptions")
        {
            Content = JsonContent.Create(new { points })
        };
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }

    private static async Task<Guid> RedeemAsync(HttpClient client, long account, string key, long points)
    {
        var response = await PostRedemptionAsync(client, account, key, points);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("redemptionId").GetGuid();
    }

    private sealed class LoyaltyFactory : WebApplicationFactory<LoyaltyConsumer>
    {
        public InMemoryServiceBus Bus { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ServiceBusClient>();
                services.AddSingleton<ServiceBusClient>(Bus);
            });
        }
    }
}
