using System.Text.Json;
using Confluent.Kafka;
using OrbitPay.Statements;

namespace OrbitPay.UnitTests;

public class StatementsTests
{
    [Fact]
    public void Lote_armazena_o_proximo_offset_de_cada_particao()
    {
        var a = new TopicPartition("card-transactions", 0);
        var b = new TopicPartition("card-transactions", 3);

        // Os upserts terminam fora de ordem; o offset armazenado é sempre o maior do lote + 1
        var stored = BatchOffsets.ToStore(new[]
        {
            new TopicPartitionOffset(a, 12), new TopicPartitionOffset(b, 7),
            new TopicPartitionOffset(a, 10), new TopicPartitionOffset(a, 11)
        });

        Assert.Equal(2, stored.Count);
        Assert.Equal(13, stored.Single(o => o.TopicPartition == a).Offset.Value);
        Assert.Equal(8, stored.Single(o => o.TopicPartition == b).Offset.Value);
    }

    [Theory]
    [InlineData(""", "standIn": true""", true)]
    [InlineData(""", "standIn": false""", false)]
    [InlineData("", false)]   // eventos gravados antes de o campo existir
    public void Extrato_mostra_a_aprovacao_em_stand_in(string field, bool expected)
    {
        var json = $$"""{ "type": "AuthorizationApproved", "version": 1{{field}} }""";
        var evt = JsonSerializer.Deserialize<AuthorizationEvent>(json, JsonSerializerOptions.Web)!;

        Assert.Equal(expected, StatementEntry.From(evt).StandIn);
    }

    [Theory]
    [InlineData("AccountEndpoint=https://127.0.0.1:8081/;AccountKey=k;", true)]
    [InlineData("AccountEndpoint=https://localhost:8081/;AccountKey=k", true)]
    [InlineData("AccountEndpoint=https://orbit.documents.azure.com:443/;AccountKey=k;", false)]
    public void Emulador_local_aceita_certificado_autoassinado(string connection, bool relaxed)
    {
        var result = StatementsCount.EmulatorFriendly(connection);

        Assert.Equal(relaxed, result.Contains("DisableServerCertificateValidation=True"));
    }

    [Fact]
    public void Connection_string_que_ja_desliga_a_validacao_fica_igual()
    {
        const string connection = "AccountEndpoint=https://127.0.0.1:8081/;AccountKey=k;DisableServerCertificateValidation=True;";

        Assert.Equal(connection, StatementsCount.EmulatorFriendly(connection));
    }

    [Theory]
    [InlineData("2026-12-11T01:39:08Z", true)]          // fração zero: o Newtonsoft omite as casas
    [InlineData("2026-12-11T01:39:08.5Z", true)]        // dentro do primeiro segundo da janela
    [InlineData("2026-12-11T01:39:08.9999999Z", true)]
    [InlineData("2026-12-11T01:39:07.9999999Z", false)] // antes da janela
    public void Limite_da_janela_inclui_o_primeiro_segundo(string occurredAt, bool inside)
    {
        var from = StatementsCount.Bound(DateTimeOffset.Parse("2026-12-11T01:39:08Z"));

        Assert.Equal(inside, string.CompareOrdinal(occurredAt, from) >= 0);
    }
}
