using System.Diagnostics;

namespace OrbitPay.DataGenerator;

public sealed class LoadReport
{
    private readonly List<(string Step, long Rows, TimeSpan Elapsed)> _steps = [];

    public async Task StepAsync(string step, Func<Task<long>> action)
    {
        Console.WriteLine($"> {step}...");
        var stopwatch = Stopwatch.StartNew();
        var rows = await action();
        stopwatch.Stop();
        _steps.Add((step, rows, stopwatch.Elapsed));
        Console.WriteLine($"  {step}: {rows:N0} linhas em {stopwatch.Elapsed.TotalSeconds:N1} s");
    }

    public void Print()
    {
        Console.WriteLine();
        Console.WriteLine("| Etapa | Linhas | Tempo (s) | Linhas/s |");
        Console.WriteLine("| --- | ---: | ---: | ---: |");
        foreach (var (step, rows, elapsed) in _steps)
        {
            var rate = rows > 0 ? (rows / elapsed.TotalSeconds).ToString("N0") : "-";
            Console.WriteLine($"| {step} | {rows:N0} | {elapsed.TotalSeconds:N1} | {rate} |");
        }
        var total = TimeSpan.FromTicks(_steps.Sum(s => s.Elapsed.Ticks));
        Console.WriteLine($"| **Total** | | **{total.TotalSeconds:N1}** | |");
    }
}