using System.Globalization;
using System.Text.Json.Nodes;

namespace OrbitPay.RunExporter;

/// <summary>
/// Roteiro opcional do teste (--script): fases, eventos manuais e o resultado da reconciliação.
/// Datas em ISO 8601; o exportador converte para segundos desde o início da janela.
/// </summary>
public sealed record RunScript(List<JsonObject> Phases, List<JsonObject> Events, JsonObject? Summary)
{
    public static RunScript Load(string path, DateTimeOffset from, int durationSec)
    {
        var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        int Seconds(JsonNode? at) =>
            Math.Clamp((int)(DateTimeOffset.Parse(at!.GetValue<string>(), CultureInfo.InvariantCulture) - from).TotalSeconds, 0, durationSec);

        var phases = (root["phases"]?.AsArray() ?? []).Select(p => new JsonObject
        {
            ["from"] = Seconds(p!["from"]),
            ["to"] = Seconds(p["to"]),
            ["kind"] = p["kind"]?.GetValue<string>() ?? "steady",
            ["label"] = p["label"]!.DeepClone()
        }).ToList();

        var events = (root["events"]?.AsArray() ?? []).Select(e => new JsonObject
        {
            ["t"] = Seconds(e!["at"]),
            ["type"] = e["type"]?.GetValue<string>() ?? "phase",
            ["title"] = e["title"]!.DeepClone(),
            ["detail"] = e["detail"]!.DeepClone()
        }).ToList();

        return new RunScript(phases, events, root["summary"]?.DeepClone().AsObject());
    }
}
