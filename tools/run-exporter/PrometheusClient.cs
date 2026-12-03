using System.Globalization;
using System.Text.Json;

namespace OrbitPay.RunExporter;

/// <summary>Consulta séries no Prometheus (query_range) alinhadas à grade do teste.</summary>
public sealed class PrometheusClient(HttpClient http, ExportOptions options)
{
    /// <summary>Retorna um valor por ponto da grade; NaN onde não há amostra.</summary>
    public async Task<double[]> RangeAsync(string query)
    {
        var values = Enumerable.Repeat(double.NaN, options.Points).ToArray();
        var url = "api/v1/query_range" +
                  $"?query={Uri.EscapeDataString(query)}" +
                  $"&start={options.From.ToUnixTimeSeconds()}" +
                  $"&end={options.To.ToUnixTimeSeconds()}" +
                  $"&step={options.StepSec}s";

        using var response = await http.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Prometheus respondeu {(int)response.StatusCode} para: {query}\n{body}");

        using var json = JsonDocument.Parse(body);
        foreach (var serie in json.RootElement.GetProperty("data").GetProperty("result").EnumerateArray())
        {
            foreach (var point in serie.GetProperty("values").EnumerateArray())
            {
                var ts = (long)point[0].GetDouble();
                var index = (int)((ts - options.From.ToUnixTimeSeconds()) / options.StepSec);
                if (index < 0 || index >= values.Length) continue;
                if (double.TryParse(point[1].GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v))
                    values[index] = v;
            }
        }
        return values;
    }
}
