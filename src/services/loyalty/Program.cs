using Confluent.Kafka;
using Dapper;
using Microsoft.Data.SqlClient;
using OrbitPay.Loyalty;
using Azure.Messaging.ServiceBus;
using Microsoft.AspNetCore.Mvc;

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

builder.AddAzureServiceBusClient("servicebus");

builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<ServiceBusClient>().CreateSender(RedemptionProcessor.QueueName));

builder.Services.AddHostedService<RedemptionProcessor>();

var app = builder.Build();
app.MapDefaultEndpoints();

// Saldo de pontos de uma conta
app.MapGet("/v1/loyalty/{accountId:long}", async (long accountId, SqlConnection connection) =>
{
    var points = await connection.QuerySingleOrDefaultAsync<long?>(
        "SELECT points FROM loyalty_points WHERE account_id = @accountId", new { accountId });

    return Results.Ok(new { accountId, points = points ?? 0 });
});

// Pede um resgate: só envia o comando e responde 202
app.MapPost("/v1/loyalty/{accountId:long}/redemptions", async (
    long accountId,
    [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
    RedemptionRequest request,
    ServiceBusSender sender,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100)
        return Results.Problem(statusCode: 400, title: "Header Idempotency-Key obrigatório (até 100 caracteres).");
    if (request.Points <= 0)
        return Results.Problem(statusCode: 400, title: "A quantidade de pontos deve ser positiva.");

    var redemptionId = RedemptionIds.From(accountId, idempotencyKey);
    var command = new RedeemPointsCommand(redemptionId, accountId, request.Points);

    await sender.SendMessageAsync(new ServiceBusMessage(BinaryData.FromObjectAsJson(command))
    {
        MessageId = redemptionId.ToString(),   // base da detecção de duplicatas do Service Bus
        Subject = "RedeemPoints",
        ContentType = "application/json"
    }, ct);

    return Results.Accepted($"/v1/loyalty/{accountId}/redemptions/{redemptionId}",
        new { redemptionId, status = "PENDING" });
});

// Consulta o status de um resgate
app.MapGet("/v1/loyalty/{accountId:long}/redemptions/{redemptionId:guid}", async (
    long accountId, Guid redemptionId, SqlConnection connection) =>
{
    var row = await connection.QuerySingleOrDefaultAsync(
        """
        SELECT redemption_id AS redemptionId, points, status, reason, requested_at AS requestedAt, completed_at AS completedAt
          FROM loyalty_redemptions
         WHERE redemption_id = @redemptionId AND account_id = @accountId
        """,
        new { redemptionId, accountId });

    return row is null
        ? Results.Ok(new { redemptionId, status = "PENDING" })   // ainda na fila
        : Results.Ok(row);
});

app.Run();