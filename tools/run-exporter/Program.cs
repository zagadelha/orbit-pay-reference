using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using OrbitPay.RunExporter;

// Exporta um teste gravado no Prometheus para o run.json lido pela página de replay.
//
// Uso:
//   dotnet run --project tools/run-exporter -- --last 20m
//   dotnet run --project tools/run-exporter -- --from 2026-12-03T22:10:00Z --to 2026-12-03T22:30:00Z --script run-script.json

var options = ExportOptions.Parse(args);
Console.WriteLine($"Prometheus: {options.Prometheus}");
Console.WriteLine($"Janela: {options.From:O} → {options.To:O} (passo {options.StepSec} s)");

using var http = new HttpClient { BaseAddress = new Uri(options.Prometheus), Timeout = TimeSpan.FromSeconds(30) };
var prometheus = new PrometheusClient(http, options);

// Janela de 20 s: com envio a cada 5 s, sempre há ao menos 3 amostras para o rate().
const string W = "[20s]";
string Quantile(double q, string metric) =>
    $"histogram_quantile({q.ToString(CultureInfo.InvariantCulture)}, sum by (le) (rate({metric}_bucket{W})))";

var tps = await prometheus.RangeAsync($"sum(rate(orbit_authorizations_total{W}))");
var p50 = await prometheus.RangeAsync(Quantile(0.50, "orbit_authorization_duration_milliseconds"));
var p95 = await prometheus.RangeAsync(Quantile(0.95, "orbit_authorization_duration_milliseconds"));
var p99 = await prometheus.RangeAsync(Quantile(0.99, "orbit_authorization_duration_milliseconds"));
var approved = await prometheus.RangeAsync(
    $"100 * sum(rate(orbit_authorizations_total{{result=\"APPROVED\"}}{W})) / sum(rate(orbit_authorizations_total{W}))");
var stip = await prometheus.RangeAsync($"sum(rate(orbit_stip_approvals_total{W})) * {options.StepSec}");
var circuit = await prometheus.RangeAsync("max(orbit_circuit_state)");
var projection = await prometheus.RangeAsync(Quantile(0.95, "orbit_statements_projection_delay_milliseconds"));
var pending = await prometheus.RangeAsync("max(orbit_outbox_pending)");
var lag = await prometheus.RangeAsync("max(orbit_statements_consumer_lag)");
var loyaltyLag = await prometheus.RangeAsync("max(orbit_loyalty_consumer_lag)");

// Sem amostra: contadores viram zero; latências e taxas ficam vazias (sem tráfego não há medida);
// gauges contínuos (circuito, outbox) repetem o último valor.
var series = new Series(
    T: Enumerable.Range(0, options.Points).Select(i => i * options.StepSec).ToArray(),
    Tps: Fill.Zero(tps, 1),
    P50: Fill.Gaps(p50, 0),
    P95: Fill.Gaps(p95, 0),
    P99: Fill.Gaps(p99, 0),
    ApprovedPct: Fill.Gaps(approved, 1),
    StipApprovals: Fill.Zero(stip, 0),
    Circuit: Fill.Forward(circuit, 0),
    ProjectionDelayP95Ms: Fill.Gaps(projection, 0),
    OutboxPending: Fill.Forward(pending, 0),
    StatementsLag: Fill.Forward(lag, 0),
    LoyaltyLag: Fill.Forward(loyaltyLag, 0));

if (series.Tps.All(v => v == 0))
    Console.WriteLine("Aviso: nenhuma autorização na janela. Confira --from/--to e se o AppHost estava no ar.");

var script = options.ScriptPath is null ? null : RunScript.Load(options.ScriptPath, options.From, options.DurationSec);
var events = AutoEvents.Detect(series, options.StepSec).Concat(script?.Events ?? []).OrderBy(e => e["t"]!.GetValue<int>()).ToList();
var phases = script?.Phases ?? [new JsonObject
{
    ["from"] = 0, ["to"] = options.DurationSec, ["kind"] = "steady",
    ["label"] = new JsonObject { ["pt"] = "Teste", ["en"] = "Test" }
}];

var run = new JsonObject
{
    ["meta"] = new JsonObject
    {
        ["runId"] = options.RunId,
        ["startedAt"] = options.From.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        ["durationSec"] = options.DurationSec,
        ["stepSec"] = options.StepSec,
        ["environment"] = options.Environment,
        ["dataset"] = new JsonObject { ["customers"] = options.Customers, ["cards"] = options.Cards },
        ["sample"] = false
    },
    ["phases"] = new JsonArray([.. phases.Select(p => p.DeepClone())]),
    ["events"] = new JsonArray([.. events.Select(e => e.DeepClone())]),
    ["summary"] = script?.Summary?.DeepClone(),
    ["series"] = series.ToJson()
};

var outPath = Path.GetFullPath(options.Out);
Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
await File.WriteAllTextAsync(outPath, run.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));

Console.WriteLine($"run.json gravado em {outPath}");
Console.WriteLine($"  {options.Points} pontos · {events.Count} eventos · pico {series.Tps.Max():0.0} TPS · " +
                  $"{series.Tps.Sum() * options.StepSec:0} transações");
return 0;
