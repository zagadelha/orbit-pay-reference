using System.Diagnostics.Metrics;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Dapper;
using Microsoft.Data.SqlClient;

namespace OrbitPay.Loyalty;

public sealed class RedemptionProcessor(
    ServiceBusClient bus,
    IServiceScopeFactory scopeFactory,
    ILogger<RedemptionProcessor> logger) : BackgroundService
{
    public const string QueueName = "loyalty-redemptions";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Meter Meter = new(LoyaltyConsumer.TelemetryName);
    private static readonly Counter<long> Redemptions = Meter.CreateCounter<long>("orbit.loyalty.redemptions");

    private ServiceBusProcessor? _processor;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _processor = bus.CreateProcessor(QueueName, new ServiceBusProcessorOptions
        {
            AutoCompleteMessages = false,   // só confirmamos depois do commit no SQL
            MaxConcurrentCalls = 4
        });

        _processor.ProcessMessageAsync += HandleAsync;
        _processor.ProcessErrorAsync += args =>
        {
            logger.LogError(args.Exception, "Erro no processador da fila {Queue}.", QueueName);
            return Task.CompletedTask;
        };

        await _processor.StartProcessingAsync(stoppingToken);
        logger.LogInformation("Processando comandos da fila {Queue}.", QueueName);
    }

    private async Task HandleAsync(ProcessMessageEventArgs args)
    {
        RedeemPointsCommand? command;
        try
        {
            command = args.Message.Body.ToObjectFromJson<RedeemPointsCommand>(Json);
            if (command is null || command.Points <= 0)
                throw new JsonException("Comando inválido.");
        }
        catch (JsonException ex)
        {
            // Mensagem malformada: repetir não adianta. Vai direto para a DLQ nativa.
            await args.DeadLetterMessageAsync(args.Message, "InvalidCommand", ex.Message);
            Redemptions.Add(1, new KeyValuePair<string, object?>("result", "dead-lettered"));
            return;
        }

        // Exceção daqui em diante: a mensagem NÃO é confirmada, o Service Bus reentrega,
        // e depois de MaxDeliveryCount tentativas ela vai sozinha para a DLQ.
        var result = await ApplyAsync(command, args.CancellationToken);

        await args.CompleteMessageAsync(args.Message);
        Redemptions.Add(1, new KeyValuePair<string, object?>("result", result));
    }

    private async Task<string> ApplyAsync(RedeemPointsCommand command, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var connection = scope.ServiceProvider.GetRequiredService<SqlConnection>();
        await connection.OpenAsync(ct);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(ct);

        // 1. Registra o resgate primeiro: se já existe, é reentrega ou duplicata.
        try
        {
            await connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO loyalty_redemptions (redemption_id, account_id, points, status)
                VALUES (@RedemptionId, @AccountId, @Points, 'PROCESSING')
                """,
                command, tx, cancellationToken: ct));
        }
        catch (SqlException ex) when (ex.Number is 2627 or 2601)
        {
            await tx.RollbackAsync(ct);
            return "duplicate";
        }

        // 2. Débito condicional: nunca deixa o saldo de pontos negativo.
        var rows = await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE loyalty_points
               SET points = points - @Points, updated_at = SYSUTCDATETIME()
             WHERE account_id = @AccountId AND points >= @Points
            """,
            command, tx, cancellationToken: ct));

        var (status, reason) = rows == 1 ? ("COMPLETED", (string?)null) : ("REJECTED", "INSUFFICIENT_POINTS");

        // 3. Status final.
        await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE loyalty_redemptions
               SET status = @Status, reason = @Reason, completed_at = SYSUTCDATETIME()
             WHERE redemption_id = @RedemptionId
            """,
            new { Status = status, Reason = reason, command.RedemptionId }, tx, cancellationToken: ct));

        await tx.CommitAsync(ct);
        return status.ToLowerInvariant();
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_processor is not null)
        {
            await _processor.StopProcessingAsync(cancellationToken);
            await _processor.DisposeAsync();
        }
        await base.StopAsync(cancellationToken);
    }
}