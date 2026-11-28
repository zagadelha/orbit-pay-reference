using Confluent.Kafka;
using Microsoft.Azure.Cosmos;
using OrbitPay.Statements;

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();

builder.AddAzureCosmosClient("cosmos", configureClientOptions: (_, options) =>
{
    // camelCase no Cosmos: "id" e "accountId" precisam bater com o documento e a partition key
    options.SerializerOptions = new CosmosSerializationOptions
    {
        PropertyNamingPolicy = CosmosPropertyNamingPolicy.CamelCase
    };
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