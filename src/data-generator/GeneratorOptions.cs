namespace OrbitPay.DataGenerator;

public sealed record GeneratorOptions(
    int Customers, int History, int Days, int Seed, int BatchSize,
    int ExportCards, string ExportPath, bool Reset)
{
    public static GeneratorOptions Parse(string[] args)
    {
        string? Get(string name)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        return new GeneratorOptions(
            Customers:   int.Parse(Get("--customers") ?? "1000000"),
            History:     int.Parse(Get("--history") ?? "1000000"),
            Days:        int.Parse(Get("--days") ?? "90"),
            Seed:        int.Parse(Get("--seed") ?? "20261201"),
            BatchSize:   int.Parse(Get("--batch") ?? "50000"),
            ExportCards: int.Parse(Get("--export-cards") ?? "50000"),
            ExportPath:  Get("--export") ?? "../../load-tests/data/cards.csv",
            Reset:       args.Contains("--reset"));
    }
}