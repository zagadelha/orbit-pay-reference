using System.Security.Cryptography;
using System.Text;

namespace OrbitPay.Loyalty;

public sealed record RedemptionRequest(long Points);

/// <summary>Comando enviado para a fila loyalty-redemptions.</summary>
public sealed record RedeemPointsCommand(Guid RedemptionId, long AccountId, long Points);

public static class RedemptionIds
{
    /// <summary>A mesma conta + Idempotency-Key gera sempre o mesmo redemptionId.</summary>
    public static Guid From(long accountId, string idempotencyKey)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{accountId}:{idempotencyKey}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}