namespace OrbitPay.Statements;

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

/// <summary>Uma linha do extrato no Cosmos DB.</summary>
public sealed record StatementEntry(
    string Id,              // = eventId: reprocessar faz upsert no mesmo documento
    string AccountId,       // partition key
    Guid AuthorizationId,
    string CardToken,
    decimal Amount,
    string Currency,
    string MerchantId,
    string Mcc,
    string Status,
    string? DeclineReason,
    bool StandIn,
    DateTime OccurredAt)
{
    public static StatementEntry From(AuthorizationEvent e) => new(
        e.EventId.ToString(),
        e.AccountId.ToString(),
        e.AuthorizationId,
        e.CardToken,
        e.Amount,
        e.Currency,
        e.MerchantId,
        e.Mcc,
        e.Type == "AuthorizationApproved" ? "APPROVED" : "DECLINED",
        e.DeclineReason,
        e.StandIn,
        e.OccurredAt);
}