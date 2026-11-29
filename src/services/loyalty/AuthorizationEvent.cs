namespace OrbitPay.Loyalty;

/// <summary>Evento publicado pela Authorization (versão 1).</summary>
public sealed record AuthorizationEvent(
    Guid EventId,
    string Type,
    int Version,
    DateTime OccurredAt,
    Guid AuthorizationId,
    string CardToken,
    long AccountId,
    decimal Amount,
    string Currency,
    string MerchantId,
    string Mcc,
    string? DeclineReason,
    bool StandIn);