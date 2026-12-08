using Confluent.Kafka;
using Microsoft.Azure.Cosmos;
using OrbitPay.Statements;

// Modo de reconciliação: conta os lançamentos no Cosmos numa janela e sai, sem consumir do Kafka.
//   dotnet run --project src/services/statements -- count --from 2026-12-08T21:00:00Z --to 2026-12-08T21:14:00Z
if (args.Length > 0 && args[0] == "count")
    return await StatementsCount.RunAsync(args[1..]);

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();

builder.AddAzureCosmosClient("cosmos", configureClientOptions: (_, options) =>
{
    // camelCase no Cosmos: "id" e "accountId" precisam bater com o documento e a partition key
    options.SerializerOptions = new CosmosSerializationOptions
    {
        PropertyNamingPolicy = CosmosPropertyNamingPolicy.CamelCase
    };

    // Agrupa os upserts concorrentes do lote em poucas requisições por partição
    options.AllowBulkExecution = true;
});

builder.AddKafkaConsumer<string, string>("kafka", settings =>
{
    settings.Config.GroupId = "statements";
    settings.Config.AutoOffsetReset = AutoOffsetReset.Earliest;  // primeira execução lê o histórico todo
    settings.Config.EnableAutoCommit = true;                      // commit periódico...
    settings.Config.EnableAutoOffsetStore = false;                // ...só dos offsets que marcamos como processados
});

builder.AddKafkaProducer<string, string>("kafka");   // para a DLQ

builder.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource(StatementsProjector.TelemetryName))
    .WithMetrics(m => m.AddMeter(StatementsProjector.TelemetryName));

builder.Services.AddHostedService<StatementsProjector>();

builder.Build().Run();
return 0;
