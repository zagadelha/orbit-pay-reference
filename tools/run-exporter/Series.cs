using System.Text.Json.Nodes;

namespace OrbitPay.RunExporter;

/// <summary>Séries do run.json: um valor a cada stepSec segundos, mesmo formato lido pelo replay.</summary>
public sealed record Series(
    int[] T, double[] Tps, double[] P50, double[] P95, double[] P99, double[] ApprovedPct,
    double[] StipApprovals, double[] Circuit, double[] ProjectionDelayP95Ms, double[] OutboxPending,
    double[] StatementsLag, double[] LoyaltyLag)
{
    public JsonObject ToJson() => new()
    {
        ["t"] = Array(T.Select(v => (double)v), 0),
        ["tps"] = Array(Tps, 1),
        ["p50"] = Array(P50, 0),
        ["p95"] = Array(P95, 0),
        ["p99"] = Array(P99, 0),
        ["approvedPct"] = Array(ApprovedPct, 1),
        ["stipApprovals"] = Array(StipApprovals, 0),
        ["circuit"] = Array(Circuit, 0),
        ["projectionDelayP95Ms"] = Array(ProjectionDelayP95Ms, 0),
        ["outboxPending"] = Array(OutboxPending, 0),
        ["statementsLag"] = Array(StatementsLag, 0),
        ["loyaltyLag"] = Array(LoyaltyLag, 0)
    };

    // NaN (sem medida) vira null no JSON; o replay desenha uma lacuna.
    private static JsonArray Array(IEnumerable<double> values, int decimals) =>
        new([.. values.Select(v => double.IsNaN(v)
            ? null
            : (JsonNode?)JsonValue.Create(decimals == 0 ? Math.Round(v) : Math.Round(v, decimals)))]);
}

public static class Fill
{
    /// <summary>Contadores: sem amostra significa nada aconteceu.</summary>
    public static double[] Zero(double[] values, int decimals) =>
        values.Select(v => double.IsNaN(v) ? 0 : Math.Round(Math.Max(0, v), decimals)).ToArray();

    /// <summary>Latências e taxas: sem amostra significa sem tráfego, então fica sem valor (NaN).</summary>
    public static double[] Gaps(double[] values, int decimals) =>
        values.Select(v => double.IsNaN(v) ? double.NaN : Math.Round(v, decimals)).ToArray();

    /// <summary>Gauges contínuos: sem amostra repete o último valor; antes da primeira amostra, zero.
    /// Nunca copia um valor para trás no tempo.</summary>
    public static double[] Forward(double[] values, int decimals)
    {
        var result = new double[values.Length];
        var last = 0d;
        for (var i = 0; i < values.Length; i++)
        {
            if (!double.IsNaN(values[i])) last = values[i];
            result[i] = Math.Round(last, decimals);
        }
        return result;
    }
}
