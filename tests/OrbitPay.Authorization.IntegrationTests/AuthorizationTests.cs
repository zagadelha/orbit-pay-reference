using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net;
using System.Net.Http.Json;
using Dapper;
using Microsoft.Data.SqlClient;

namespace OrbitPay.Authorization.IntegrationTests;

[Collection("sql")]
public sealed class ConcurrencyTests(SqlServerFixture db)
{
    [Fact]
    public async Task Cem_requisicoes_paralelas_com_a_mesma_chave_geram_uma_unica_autorizacao()
    {
        var (accountId, token) = await TestData.NewCardAsync(db.ConnectionString, limit: 1000m);
        await using var factory = new AuthorizationApiFactory(new FakeNetworkHandler());
        var client = factory.CreateClient();
        var key = $"idem-{Guid.NewGuid():N}";

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 100).Select(_ => Api.AuthorizeAsync(client, key, token, 10m)));

        // Quem chega enquanto a primeira está em andamento recebe 409 (ADR-0012); as demais, a mesma resposta
        Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }));
        Assert.Contains(responses, r => r.StatusCode == HttpStatusCode.OK);

        var ok = responses.Where(r => r.StatusCode == HttpStatusCode.OK).ToList();
        var ids = await Task.WhenAll(ok.Select(async r =>
            (await r.Content.ReadFromJsonAsync<AuthorizationResponse>())!.AuthorizationId));
        Assert.Single(ids.Distinct());

        // Depois de concluída, um reenvio devolve a mesma autorização
        var retry = await Api.AuthorizeAsync(client, key, token, 10m);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(ids[0], (await retry.Content.ReadFromJsonAsync<AuthorizationResponse>())!.AuthorizationId);

        await using var connection = new SqlConnection(db.ConnectionString);
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM authorizations WHERE card_token = @token", new { token }));
        Assert.Equal(990m, await connection.ExecuteScalarAsync<decimal>(
            "SELECT available FROM accounts WHERE account_id = @accountId", new { accountId }));
    }

    [Fact]
    public async Task Duzentas_compras_paralelas_nunca_deixam_o_saldo_negativo()
    {
        var (accountId, token) = await TestData.NewCardAsync(db.ConnectionString, limit: 1000m);
        await using var factory = new AuthorizationApiFactory(new FakeNetworkHandler());
        var client = factory.CreateClient();

        // 200 compras de 10 € contra 1.000 € de limite: só cabem 100
        var responses = await Task.WhenAll(
            Enumerable.Range(0, 200).Select(i => Api.AuthorizeAsync(client, $"race-{Guid.NewGuid():N}", token, 10m)));

        var bodies = await Task.WhenAll(responses.Select(r =>
            r.Content.ReadFromJsonAsync<AuthorizationResponse>()));

        Assert.Equal(100, bodies.Count(b => b!.Status == "APPROVED"));
        Assert.Equal(100, bodies.Count(b => b!.DeclineReason == "INSUFFICIENT_FUNDS"));

        await using var connection = new SqlConnection(db.ConnectionString);
        Assert.Equal(0m, await connection.ExecuteScalarAsync<decimal>(
            "SELECT available FROM accounts WHERE account_id = @accountId", new { accountId }));
    }
}

[Collection("sql")]
public sealed class StandInTests(SqlServerFixture db)
{
    [Fact]
    public async Task Com_a_rede_fora_compra_pequena_e_aprovada_via_stip()
    {
        var (_, token) = await TestData.NewCardAsync(db.ConnectionString, limit: 1000m);
        await using var factory = new AuthorizationApiFactory(new FakeNetworkHandler { Down = true });
        var client = factory.CreateClient();

        var response = await Api.AuthorizeAsync(client, $"stip-{Guid.NewGuid():N}", token, 10m);
        var body = await response.Content.ReadFromJsonAsync<AuthorizationResponse>();

        Assert.Equal("APPROVED", body!.Status);

        await using var connection = new SqlConnection(db.ConnectionString);
        Assert.True(await connection.ExecuteScalarAsync<bool>(
            "SELECT stand_in FROM authorizations WHERE authorization_id = @id", new { id = body.AuthorizationId }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Evento_informa_se_a_compra_foi_aprovada_em_stand_in(bool networkDown)
    {
        var (_, token) = await TestData.NewCardAsync(db.ConnectionString, limit: 1000m);
        await using var factory = new AuthorizationApiFactory(new FakeNetworkHandler { Down = networkDown });

        await Api.AuthorizeAsync(factory.CreateClient(), $"stip-{Guid.NewGuid():N}", token, 10m);

        await using var connection = new SqlConnection(db.ConnectionString);
        var payload = await connection.QuerySingleAsync<string>(
            "SELECT payload FROM outbox WHERE partition_key = @token", new { token });
        using var evt = JsonDocument.Parse(payload);
        Assert.Equal("AuthorizationApproved", evt.RootElement.GetProperty("type").GetString());
        Assert.True(evt.RootElement.TryGetProperty("standIn", out var standIn), "O evento não traz o campo standIn.");
        Assert.Equal(networkDown, standIn.GetBoolean());
    }

    [Fact]
    public async Task Com_a_rede_fora_compra_grande_e_recusada()
    {
        var (accountId, token) = await TestData.NewCardAsync(db.ConnectionString, limit: 1000m);
        await using var factory = new AuthorizationApiFactory(new FakeNetworkHandler { Down = true });
        var client = factory.CreateClient();

        var response = await Api.AuthorizeAsync(client, $"stip-{Guid.NewGuid():N}", token, 100m);
        var body = await response.Content.ReadFromJsonAsync<AuthorizationResponse>();

        Assert.Equal("DECLINED", body!.Status);
        Assert.Equal("NETWORK_UNAVAILABLE", body.DeclineReason);

        await using var connection = new SqlConnection(db.ConnectionString);
        Assert.Equal(1000m, await connection.ExecuteScalarAsync<decimal>(
            "SELECT available FROM accounts WHERE account_id = @accountId", new { accountId }));
    }
}

[Collection("sql")]
public sealed class PendingKeyTests(SqlServerFixture db)
{
    [Fact]
    public async Task Reenvio_durante_a_chamada_a_rede_recebe_409_e_depois_a_mesma_resposta()
    {
        var (_, token) = await TestData.NewCardAsync(db.ConnectionString, limit: 1000m);
        await using var factory = new AuthorizationApiFactory(new FakeNetworkHandler { Delay = TimeSpan.FromMilliseconds(200) });
        var client = factory.CreateClient();
        var key = $"pend-{Guid.NewGuid():N}";
        await Api.AuthorizeAsync(client, $"warm-{Guid.NewGuid():N}", token, 1m);   // aquece a API

        var first = Api.AuthorizeAsync(client, key, token, 10m);
        await Task.Delay(80);
        var duplicate = await Api.AuthorizeAsync(client, key, token, 10m);

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var original = await first;
        var retry = await Api.AuthorizeAsync(client, key, token, 10m);
        Assert.Equal(HttpStatusCode.OK, original.StatusCode);
        Assert.Equal(
            (await original.Content.ReadFromJsonAsync<AuthorizationResponse>())!.AuthorizationId,
            (await retry.Content.ReadFromJsonAsync<AuthorizationResponse>())!.AuthorizationId);
    }

    [Fact]
    public async Task Reserva_abandonada_ha_mais_de_30_s_e_retomada_pelo_reenvio()
    {
        var (accountId, token) = await TestData.NewCardAsync(db.ConnectionString, limit: 1000m);
        var key = $"stale-{Guid.NewGuid():N}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(Api.Body(token, 10m), new JsonSerializerOptions(JsonSerializerDefaults.Web))));

        // Um processo reservou a chave e caiu antes de concluir
        await using (var connection = new SqlConnection(db.ConnectionString))
            await connection.ExecuteAsync(
                """
                INSERT INTO idempotency_keys (idempotency_key, request_hash, created_at, expires_at)
                VALUES (@key, @hash, DATEADD(MINUTE, -1, SYSUTCDATETIME()), DATEADD(HOUR, 24, SYSUTCDATETIME()))
                """, new { key, hash });

        await using var factory = new AuthorizationApiFactory(new FakeNetworkHandler());
        var response = await Api.AuthorizeAsync(factory.CreateClient(), key, token, 10m);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("APPROVED", (await response.Content.ReadFromJsonAsync<AuthorizationResponse>())!.Status);

        await using var check = new SqlConnection(db.ConnectionString);
        Assert.Equal(990m, await check.ExecuteScalarAsync<decimal>(
            "SELECT available FROM accounts WHERE account_id = @accountId", new { accountId }));
    }

    [Fact]
    public async Task Com_a_rede_lenta_a_conexao_volta_ao_pool_durante_a_chamada()
    {
        var (_, token) = await TestData.NewCardAsync(db.ConnectionString, limit: 1000m);
        var original = Environment.GetEnvironmentVariable("ConnectionStrings__orbitdb");

        // Pool de UMA conexão e rede a 200 ms. Se a conexão ficasse presa durante a chamada, dez compras
        // levariam pelo menos 10 × 200 ms em fila; liberada, as chamadas à rede correm em paralelo.
        Environment.SetEnvironmentVariable("ConnectionStrings__orbitdb",
            new SqlConnectionStringBuilder(db.ConnectionString) { MaxPoolSize = 1 }.ConnectionString);
        try
        {
            await using var factory = new AuthorizationApiFactory(new FakeNetworkHandler { Delay = TimeSpan.FromMilliseconds(200) });
            var client = factory.CreateClient();
            await Api.AuthorizeAsync(client, $"warm-{Guid.NewGuid():N}", token, 1m);   // aquece a API e o pool

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var responses = await Task.WhenAll(
                Enumerable.Range(0, 10).Select(_ => Api.AuthorizeAsync(client, $"pool-{Guid.NewGuid():N}", token, 1m)));
            watch.Stop();

            Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
            Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(1500),
                $"10 compras levaram {watch.ElapsedMilliseconds} ms com uma conexão: a conexão ficou presa durante a chamada à rede.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("ConnectionStrings__orbitdb", original);
        }
    }
}

[Collection("sql")]
public sealed class DurabilityTests(SqlServerFixture db)
{
    [Fact]
    public async Task Migracao_permite_durabilidade_adiada_para_a_reserva_da_chave()
    {
        await using var connection = new SqlConnection(db.ConnectionString);

        // 1 = ALLOWED: cada transação escolhe; o padrão continua durável (ADR-0013)
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>(
            "SELECT delayed_durability FROM sys.databases WHERE name = DB_NAME()"));
    }
}
