using Confluent.Kafka;
using Dapper;
using Microsoft.Data.SqlClient;
using OrbitPay.Loyalty;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddSqlServerClient("orbitdb");

builder.AddKafkaConsumer<string, string>("kafka", settings =>
{
    settings.Config.GroupId = "loyalty-replay";
    settings.Config.AutoOffsetReset = AutoOffsetReset.Earliest;
    settings.Config.EnableAutoCommit = true;
    settings.Config.EnableAutoOffsetStore = false;
});

builder.AddKafkaProducer<string, string>("kafka");   // para a DLQ

builder.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource(LoyaltyConsumer.TelemetryName))
    .WithMetrics(m => m.AddMeter(LoyaltyConsumer.TelemetryName));

builder.Services.AddHostedService<LoyaltyConsumer>();

var app = builder.Build();
app.MapDefaultEndpoints();

// Saldo de pontos de uma conta
app.MapGet("/v1/loyalty/{accountId:long}", async (long accountId, SqlConnection connection) =>
{
    var points = await connection.QuerySingleOrDefaultAsync<long?>(
        "SELECT points FROM loyalty_points WHERE account_id = @accountId", new { accountId });

    return Results.Ok(new { accountId, points = points ?? 0 });
});

app.Run();