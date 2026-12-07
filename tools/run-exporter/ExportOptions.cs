using System.Globalization;
using System.Text.RegularExpressions;

namespace OrbitPay.RunExporter;

public sealed record ExportOptions(
    string Prometheus, DateTimeOffset From, DateTimeOffset To, int StepSec,
    string Out, string RunId, string Environment, string? ScriptPath, long Customers, long Cards)
{
    public int DurationSec => (int)(To - From).TotalSeconds;
    public int Points => DurationSec / StepSec + 1;

    public static ExportOptions Parse(string[] args)
    {
        string? Get(string name)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        var step = int.Parse(Get("--step") ?? "5", CultureInfo.InvariantCulture);
        DateTimeOffset to, from;

        if (Get("--last") is { } last)
        {
            to = Align(DateTimeOffset.UtcNow, step);
            from = to - ParseDuration(last);
        }
        else
        {
            from = Align(DateTimeOffset.Parse(Get("--from") ?? throw new ArgumentException("Informe --from e --to, ou --last (ex.: --last 20m)."), CultureInfo.InvariantCulture), step);
            to = Align(DateTimeOffset.Parse(Get("--to") ?? throw new ArgumentException("Informe --to."), CultureInfo.InvariantCulture), step);
        }

        if (to <= from) throw new ArgumentException("--to precisa ser depois de --from.");

        return new ExportOptions(
            Prometheus: Get("--prometheus") ?? "http://localhost:9090",
            From: from.ToUniversalTime(), To: to.ToUniversalTime(), StepSec: step,
            Out: Get("--out") ?? "../../frontend/replay/run.json",
            RunId: Get("--run-id") ?? $"run-{from.UtcDateTime:yyyy-MM-dd-HHmm}",
            Environment: Get("--environment") ?? "local · Docker Desktop",
            ScriptPath: Get("--script"),
            Customers: long.Parse(Get("--customers") ?? "1000000", CultureInfo.InvariantCulture),
            Cards: long.Parse(Get("--cards") ?? "1299579", CultureInfo.InvariantCulture));
    }

    private static DateTimeOffset Align(DateTimeOffset t, int step) =>
        DateTimeOffset.FromUnixTimeSeconds(t.ToUnixTimeSeconds() / step * step);

    private static TimeSpan ParseDuration(string text)
    {
        var m = Regex.Match(text, @"^(\d+)([smh])$");
        if (!m.Success) throw new ArgumentException("--last aceita valores como 90s, 20m ou 2h.");
        var n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return m.Groups[2].Value switch { "s" => TimeSpan.FromSeconds(n), "m" => TimeSpan.FromMinutes(n), _ => TimeSpan.FromHours(n) };
    }
}
