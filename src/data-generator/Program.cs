using Microsoft.Data.SqlClient;
using OrbitPay.DataGenerator;

Console.OutputEncoding = System.Text.Encoding.UTF8;

var options = GeneratorOptions.Parse(args);
var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__orbitdb")
    ?? throw new InvalidOperationException("Connection string 'orbitdb' não encontrada.");

Console.WriteLine($"Orbit Pay · gerador de dados · semente {options.Seed}");
Console.WriteLine($"{options.Customers:N0} clientes, {options.History:N0} transações em {options.Days} dias");

await using var connection = new SqlConnection(connectionString);
await connection.OpenAsync();
var database = new Database(connection);
var report = new LoadReport();

if (await database.HasGeneratedDataAsync())
{
    if (!options.Reset)
    {
        Console.WriteLine("Já existem dados gerados. Rode com --reset para recriar.");
        return 0;
    }
    await report.StepAsync("Limpeza dos dados anteriores", database.ResetAsync);
}

var data = new SyntheticData(options);
var loader = new BulkLoader(connection, options.BatchSize);

await database.DisableIndexesAsync();
await report.StepAsync("customers", () => loader.LoadAsync(SyntheticData.CustomersSpec, data.Customers()));
await report.StepAsync("accounts", () => loader.LoadAsync(SyntheticData.AccountsSpec, data.Accounts()));
await report.StepAsync("cards", () => loader.LoadAsync(SyntheticData.CardsSpec, data.Cards()));
await report.StepAsync("merchants", () => loader.LoadAsync(SyntheticData.MerchantsSpec, data.Merchants()));
await report.StepAsync("authorizations (histórico)", () => loader.LoadAsync(SyntheticData.HistorySpec, data.History()));
await report.StepAsync("Reconstrução dos índices", database.RebuildIndexesAsync);
await report.StepAsync("Revalidação das constraints", database.RetrustConstraintsAsync);
await report.StepAsync("Exportação de cartões para o k6",
    async () => await data.ExportCardTokensAsync(options.ExportPath, options.ExportCards));

report.Print();
await database.PrintSizesAsync();
Console.WriteLine($"\nCartões exportados para {Path.GetFullPath(options.ExportPath)}");
return 0;