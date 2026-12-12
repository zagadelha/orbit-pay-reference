using System.Globalization;
using System.Text.Json;
using Microsoft.Azure.Cosmos;

namespace OrbitPay.Statements;

/// <summary>
/// Reconciliação: quantos lançamentos o extrato tem numa janela de tempo. O resultado entra no
/// reconcile.sql (variável COSMOS) e é comparado com as autorizações gravadas no SQL.
/// </summary>
public static class StatementsCount
{
    public static async Task<int> RunAsync(string[] args)
    {
        string? Arg(string name)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        if (Arg("--from") is not { } fromText || Arg("--to") is not { } toText)
        {
            Console.Error.WriteLine("Uso: count --from <ISO 8601> --to <ISO 8601> [--connection <connection string>]");
            return 2;
        }

        // A connection string do emulador está no painel do Aspire (statements → ConnectionStrings__cosmos).
        var connection = Arg("--connection") ?? Environment.GetEnvironmentVariable("ConnectionStrings__cosmos");
        if (string.IsNullOrWhiteSpace(connection))
        {
            Console.Error.WriteLine("Informe --connection ou a variável ConnectionStrings__cosmos.");
            return 2;
        }

        var from = DateTimeOffset.Parse(fromText, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
        var to = DateTimeOffset.Parse(toText, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);

        using var client = new CosmosClient(EmulatorFriendly(connection), new CosmosClientOptions
        {
            ConnectionMode = ConnectionMode.Gateway,   // o emulador em container só responde pelo gateway
            LimitToEndpoint = true
        });
        var container = client.GetContainer(StatementsProjector.DatabaseName, StatementsProjector.ContainerName);

        // occurredAt é gravado em ISO 8601 UTC, então a comparação de texto segue a ordem do tempo, desde que
        // os limites tenham a fração de segundo (ver Bound).
        var query = new QueryDefinition(
                "SELECT VALUE COUNT(1) FROM c WHERE c.occurredAt >= @from AND c.occurredAt < @to")
            .WithParameter("@from", Bound(from))
            .WithParameter("@to", Bound(to));

        long total = 0;
        using var iterator = container.GetItemQueryIterator<long>(query);
        while (iterator.HasMoreResults)
            foreach (var count in await iterator.ReadNextAsync())
                total += count;

        Console.WriteLine(JsonSerializer.Serialize(new { statements = total, from = Iso(from), to = Iso(to) }));
        return 0;
    }

    /// <summary>
    /// Limite da janela no formato gravado no Cosmos, com sete casas decimais. Sem a fração, "…08Z" fica
    /// DEPOIS de "…08.5Z" na comparação de texto ('Z' &gt; '.'), e o primeiro segundo da janela sumia da contagem.
    /// </summary>
    public static string Bound(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    private static string Iso(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>O emulador usa certificado autoassinado: só para endereço local, aceita sem validar.</summary>
    public static string EmulatorFriendly(string connection)
    {
        var local = connection.Contains("://localhost", StringComparison.OrdinalIgnoreCase) ||
                    connection.Contains("://127.0.0.1", StringComparison.Ordinal);
        if (!local || connection.Contains("DisableServerCertificateValidation", StringComparison.OrdinalIgnoreCase))
            return connection;

        return connection.TrimEnd(';') + ";DisableServerCertificateValidation=True;";
    }
}
