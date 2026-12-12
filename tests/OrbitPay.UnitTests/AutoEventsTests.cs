using OrbitPay.RunExporter;

namespace OrbitPay.UnitTests;

public class AutoEventsTests
{
    private static Series WithCircuit(params double[] circuit)
    {
        var n = circuit.Length;
        double[] Fill(double v) => Enumerable.Repeat(v, n).ToArray();
        return new Series(
            T: Enumerable.Range(0, n).Select(i => i * 5).ToArray(),
            Tps: Fill(10), P50: Fill(50), P95: Fill(80), P99: Fill(100), ApprovedPct: Fill(97),
            StipApprovals: Fill(0), Circuit: circuit, ProjectionDelayP95Ms: Fill(500),
            OutboxPending: Fill(0), StatementsLag: Fill(0), LoyaltyLag: Fill(0));
    }

    [Fact]
    public void Circuito_que_volta_de_meio_aberto_para_aberto_reabre()
    {
        // 0 fechado, 1 aberto, 2 meio-aberto (valores da métrica orbit.circuit.state)
        var titles = AutoEvents.Detect(WithCircuit(0, 1, 1, 2, 1, 2, 0), 5)
            .Select(e => e["title"]!["pt"]!.GetValue<string>())
            .Where(t => t.StartsWith("Circuit"))
            .ToList();

        Assert.Equal(new[] { "Circuit breaker abre", "Circuito reabre", "Circuito fecha" }, titles);
    }
}
