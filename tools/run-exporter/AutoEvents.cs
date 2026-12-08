using System.Text.Json.Nodes;

namespace OrbitPay.RunExporter;

/// <summary>Eventos deduzidos das próprias séries: abertura e fechamento do circuito, pico e meta do extrato.</summary>
public static class AutoEvents
{
    private const double ProjectionTargetMs = 2000;

    public static IEnumerable<JsonObject> Detect(Series s, int step)
    {
        yield return Event(0, "phase", "Teste iniciado", "Test started",
            "Início da janela exportada do Prometheus.", "Start of the window exported from Prometheus.");

        for (var i = 1; i < s.Circuit.Length; i++)
        {
            var before = (int)s.Circuit[i - 1];
            var now = (int)s.Circuit[i];
            if (now == before) continue;

            if (now == 1 && before == 2)
                yield return Event(s.T[i], "chaos", "Circuito reabre", "Circuit reopens",
                    "A chamada de teste encontrou a rede ainda lenta e o circuito voltou a abrir.",
                    "The probe call found the network still slow and the circuit opened again.");
            else if (now == 1)
                yield return Event(s.T[i], "chaos", "Circuit breaker abre", "Circuit breaker opens",
                    "As chamadas à rede de cartões passam a falhar de imediato. O stand-in aprova compras abaixo de 50 €.",
                    "Calls to the card network now fail fast. Stand-in processing approves purchases under €50.");
            else if (now == 0)
                yield return Event(s.T[i], "phase", "Circuito fecha", "Circuit closes",
                    "A chamada de teste à rede funciona e o tráfego volta a passar por ela.",
                    "The probe call to the network succeeds and traffic flows through it again.");
        }

        var peak = Array.IndexOf(s.Tps, s.Tps.Max());
        if (s.Tps[peak] > 0)
            yield return Event(s.T[peak], "phase", $"Pico de {s.Tps[peak]:0} TPS", $"Peak of {s.Tps[peak]:0} TPS",
                double.IsNaN(s.P99[peak]) ? "Maior throughput da execução." : $"Maior throughput da execução, com p99 de {s.P99[peak]:0} ms.",
                double.IsNaN(s.P99[peak]) ? "Highest throughput of the run." : $"Highest throughput of the run, with p99 at {s.P99[peak]:0} ms.");

        var breach = Array.FindIndex(s.ProjectionDelayP95Ms, v => v > ProjectionTargetMs);
        if (breach >= 0)
        {
            var worst = s.ProjectionDelayP95Ms.Where(v => !double.IsNaN(v)).Max();
            yield return Event(s.T[breach], "finding", "Extrato acima da meta de 2 s", "Statement above the 2 s target",
                $"O atraso p95 do extrato passou de 2 s e chegou a {worst / 1000:0.0} s.",
                $"The p95 statement delay went above 2 s and reached {worst / 1000:0.0} s.");
        }
    }

    public static JsonObject Event(int t, string type, string titlePt, string titleEn, string detailPt, string detailEn) => new()
    {
        ["t"] = t,
        ["type"] = type,
        ["title"] = new JsonObject { ["pt"] = titlePt, ["en"] = titleEn },
        ["detail"] = new JsonObject { ["pt"] = detailPt, ["en"] = detailEn }
    };
}
