using System.Security.Cryptography;
using System.Text;

namespace OrbitPay.DataGenerator;

public sealed record Column(string Name, Type Type);
public sealed record TableSpec(string Name, Column[] Columns);

/// <summary>
/// Gera a base sintética de forma determinística: a mesma semente produz sempre os mesmos dados.
/// Clientes, contas, cartões e comerciantes ficam em memória (arrays compactos);
/// o histórico de transações é gerado em streaming.
/// </summary>
public sealed class SyntheticData
{
    public const long FirstAccountId = 1001;   // 1..3 são as contas de demonstração
    private const int MerchantCount = 50_000;

    private static readonly string[] Segments = ["MASS", "PREMIUM", "BUSINESS"];
    private static readonly string[] Regions = ["Norte", "Centro", "Lisboa", "Alentejo", "Algarve", "Acores", "Madeira"];
    private static readonly double[] RegionWeights = [35, 22, 28, 5, 4, 3, 3];

    // MCC, peso no volume de transações, mediana do valor (€) e dispersão log-normal
    private static readonly (string Mcc, double Weight, double Median, double Sigma)[] Mccs =
    [
        ("5411", 35, 32, 0.70),   // supermercados
        ("5541", 15, 50, 0.45),   // combustível
        ("5812", 12, 22, 0.60),   // restaurantes
        ("5912",  7, 18, 0.60),   // farmácias
        ("5651",  8, 55, 0.80),   // vestuário
        ("5732",  4, 180, 0.90),  // eletrônicos
        ("4111",  6,  8, 0.50),   // transportes
        ("5999", 13, 40, 0.90)    // outros varejos
    ];

    // Curva de 24 horas: madrugada vazia, picos no almoço e no fim da tarde
    private static readonly double[] HourWeights =
        [0.4, 0.2, 0.1, 0.1, 0.1, 0.3, 0.8, 1.6, 2.6, 3.4, 4.0, 4.6, 6.2, 6.6, 5.0, 4.4, 4.6, 5.4, 6.4, 6.6, 5.2, 3.6, 2.0, 1.0];

    // Domingo..Sábado: mais movimento na sexta e no sábado
    private static readonly double[] WeekdayWeights = [0.80, 0.95, 0.95, 1.00, 1.05, 1.20, 1.30];

    public static readonly TableSpec CustomersSpec = new("customers",
    [
        new("customer_id", typeof(long)), new("segment", typeof(string)),
        new("region", typeof(string)), new("created_at", typeof(DateTime))
    ]);

    public static readonly TableSpec AccountsSpec = new("accounts",
    [
        new("account_id", typeof(long)), new("customer_id", typeof(long)),
        new("credit_limit", typeof(decimal)), new("available", typeof(decimal)),
        new("currency", typeof(string)), new("updated_at", typeof(DateTime))
    ]);

    public static readonly TableSpec CardsSpec = new("cards",
    [
        new("card_token", typeof(string)), new("account_id", typeof(long)),
        new("status", typeof(string)), new("is_additional", typeof(bool)), new("created_at", typeof(DateTime))
    ]);

    public static readonly TableSpec MerchantsSpec = new("merchants",
    [
        new("merchant_id", typeof(string)), new("mcc", typeof(string)), new("region", typeof(string))
    ]);

    public static readonly TableSpec HistorySpec = new("authorizations",
    [
        new("card_token", typeof(string)), new("account_id", typeof(long)), new("amount", typeof(decimal)),
        new("currency", typeof(string)), new("merchant_id", typeof(string)), new("mcc", typeof(string)),
        new("status", typeof(string)), new("decline_reason", typeof(string)), new("stand_in", typeof(bool)),
        new("created_at", typeof(DateTime)), new("is_historical", typeof(bool))
    ]);

    private readonly GeneratorOptions _options;
    private readonly DateTime _end = DateTime.UtcNow.Date;

    private readonly byte[] _segment, _region;
    private readonly short[] _ageDays;
    private readonly decimal[] _limit, _available;

    private readonly int[] _cardCustomer;
    private readonly bool[] _cardAdditional, _cardBlocked;
    private readonly double[] _cardCumWeight;

    private readonly byte[] _merchantMcc, _merchantRegion;
    private readonly int[][] _merchantsByMcc;

    public int CardCount => _cardCustomer.Length;

    public SyntheticData(GeneratorOptions options)
    {
        _options = options;
        var rng = new Random(options.Seed);
        var regionCum = Cumulative(RegionWeights);
        var n = options.Customers;

        // Clientes e contas (uma conta por cliente)
        _segment = new byte[n]; _region = new byte[n]; _ageDays = new short[n];
        _limit = new decimal[n]; _available = new decimal[n];
        for (var i = 0; i < n; i++)
        {
            var r = rng.NextDouble();
            _segment[i] = (byte)(r < 0.85 ? 0 : r < 0.97 ? 1 : 2);
            _region[i] = (byte)Pick(rng, regionCum);
            _ageDays[i] = (short)rng.Next(0, 1825);

            _limit[i] = _segment[i] switch
            {
                0 => 250 + 50 * rng.Next(0, 46),        // 250 a 2.500
                1 => 2500 + 100 * rng.Next(0, 76),      // 2.500 a 10.000
                _ => 5000 + 500 * rng.Next(0, 41)       // 5.000 a 25.000
            };
            _available[i] = Math.Round(_limit[i] * (decimal)(1 - rng.NextDouble() * 0.6), 2);
        }

        // Cartões: um titular por conta e ~30% com um adicional
        var cardCustomer = new List<int>(n * 13 / 10);
        var cardAdditional = new List<bool>(n * 13 / 10);
        for (var i = 0; i < n; i++)
        {
            cardCustomer.Add(i); cardAdditional.Add(false);
            if (rng.NextDouble() < 0.30) { cardCustomer.Add(i); cardAdditional.Add(true); }
        }
        _cardCustomer = [.. cardCustomer];
        _cardAdditional = [.. cardAdditional];
        _cardBlocked = new bool[_cardCustomer.Length];
        _cardCumWeight = new double[_cardCustomer.Length];

        // Atividade com cauda longa: poucos cartões concentram muitas transações
        double acc = 0;
        for (var c = 0; c < _cardCustomer.Length; c++)
        {
            _cardBlocked[c] = rng.NextDouble() < 0.025;
            var weight = Math.Exp(Normal(rng)) * (_segment[_cardCustomer[c]] == 2 ? 4 : 1);
            acc += weight;
            _cardCumWeight[c] = acc;
        }

        // Comerciantes
        var mccCum = Cumulative(Mccs.Select(m => m.Weight));
        _merchantMcc = new byte[MerchantCount]; _merchantRegion = new byte[MerchantCount];
        var byMcc = Mccs.Select(_ => new List<int>()).ToArray();
        for (var m = 0; m < MerchantCount; m++)
        {
            _merchantMcc[m] = (byte)Pick(rng, mccCum);
            _merchantRegion[m] = (byte)Pick(rng, regionCum);
            byMcc[_merchantMcc[m]].Add(m);
        }
        _merchantsByMcc = byMcc.Select(l => l.ToArray()).ToArray();
    }

    public IEnumerable<object?[]> Customers()
    {
        for (var i = 0; i < _segment.Length; i++)
            yield return [FirstAccountId + i, Segments[_segment[i]], Regions[_region[i]], _end.AddDays(-_ageDays[i])];
    }

    public IEnumerable<object?[]> Accounts()
    {
        for (var i = 0; i < _segment.Length; i++)
            yield return [FirstAccountId + i, FirstAccountId + i, _limit[i], _available[i], "EUR", _end];
    }

    public IEnumerable<object?[]> Cards()
    {
        for (var c = 0; c < _cardCustomer.Length; c++)
        {
            var customer = _cardCustomer[c];
            yield return [CardToken(c), FirstAccountId + customer, _cardBlocked[c] ? "BLOCKED" : "ACTIVE",
                          _cardAdditional[c], _end.AddDays(-_ageDays[customer])];
        }
    }

    public IEnumerable<object?[]> Merchants()
    {
        for (var m = 0; m < MerchantCount; m++)
            yield return [MerchantId(m), Mccs[_merchantMcc[m]].Mcc, Regions[_merchantRegion[m]]];
    }

    public IEnumerable<object?[]> History()
    {
        var rng = new Random(_options.Seed + 1);
        var mccCum = Cumulative(Mccs.Select(m => m.Weight));
        var hourCum = Cumulative(HourWeights);
        var start = _end.AddDays(-_options.Days);
        var dayCum = Cumulative(Enumerable.Range(0, _options.Days)
                                          .Select(d => WeekdayWeights[(int)start.AddDays(d).DayOfWeek]));

        for (var k = 0; k < _options.History; k++)
        {
            var c = Pick(rng, _cardCumWeight);
            var mi = Pick(rng, mccCum);
            var (mcc, _, median, sigma) = Mccs[mi];
            var merchants = _merchantsByMcc[mi];
            var merchant = merchants[rng.Next(merchants.Length)];
            var amount = Math.Round((decimal)Math.Clamp(median * Math.Exp(sigma * Normal(rng)), 0.5, 5000), 2);

            var timestamp = start.AddDays(Pick(rng, dayCum))
                                 .AddHours(Pick(rng, hourCum))
                                 .AddSeconds(rng.Next(3600))
                                 .AddMilliseconds(rng.Next(1000));

            string status = "APPROVED"; string? reason = null;
            if (_cardBlocked[c]) { status = "DECLINED"; reason = "CARD_BLOCKED"; }
            else
            {
                var r = rng.NextDouble();
                if (r < 0.065) { status = "DECLINED"; reason = "INSUFFICIENT_FUNDS"; }
                else if (r < 0.070) { status = "DECLINED"; reason = "NETWORK_DECLINED"; }
            }

            yield return [CardToken(c), FirstAccountId + _cardCustomer[c], amount, "EUR", MerchantId(merchant),
                          mcc, status, reason, false, timestamp, true];
        }
    }

    /// <summary>Amostra de cartões ativos para os testes de carga do k6.</summary>
    public async Task<int> ExportCardTokensAsync(string path, int count)
    {
        var rng = new Random(_options.Seed + 2);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await using var writer = new StreamWriter(path);
        await writer.WriteLineAsync("card_token,account_id");

        var written = 0;
        while (written < count)
        {
            var c = rng.Next(_cardCustomer.Length);
            if (_cardBlocked[c]) continue;
            await writer.WriteLineAsync($"{CardToken(c)},{FirstAccountId + _cardCustomer[c]}");
            written++;
        }
        return written;
    }

    private string CardToken(int card) =>
        "tok_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{_options.Seed}:{card}")))[..24];

    private static string MerchantId(int merchant) => $"mer_{merchant + 1:D6}";

    private static double[] Cumulative(IEnumerable<double> weights)
    {
        double acc = 0;
        return weights.Select(w => acc += w).ToArray();
    }

    private static int Pick(Random rng, double[] cumulative)
    {
        var target = rng.NextDouble() * cumulative[^1];
        var i = Array.BinarySearch(cumulative, target);
        return Math.Min(i < 0 ? ~i : i, cumulative.Length - 1);
    }

    private static double Normal(Random rng) =>
        Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());
}