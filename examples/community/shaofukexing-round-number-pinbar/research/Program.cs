using System.Globalization;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Examples;

// Usage: Research <plan.json> <out.csv> [parallelism]
//        Research catalog <data> <catalog-dir>    writes one data set for the CLI to back-test
// The plan names variants (document path + parameter overrides) and data sets; every variant runs on every data set.
CultureInfo inv = CultureInfo.InvariantCulture;
CurrencyPair instrument = TestData.BtcUsdt();
CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));

if (!Generate("up", 7, 500).SequenceEqual(TestData.RandomWalkBars(instrument, series, 500)))
{
    throw new InvalidOperationException("The 'up' generator no longer matches TestData.RandomWalkBars.");
}

if (args[0] == "catalog")
{
    IReadOnlyList<Bar> written = Load(args[1]);
    MarketArchive archive = new(args[2]);
    await archive.WriteInstrumentsAsync([instrument]);
    await archive.WriteBarsAsync(written);
    Console.WriteLine($"Wrote {written.Count} bars to {args[2]}");
    return 0;
}

Plan plan = JsonSerializer.Deserialize<Plan>(File.ReadAllText(args[0]), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
int parallel = args.Length > 2 ? int.Parse(args[2], inv) : Environment.ProcessorCount;
using StreamWriter output = new(args[1]);
output.WriteLine("variant,data,market_pct,return_pct,max_dd_pct,fees,gross_pnl,net_pnl,turnover,closed,winners,profit_factor,avg_exposure_pct,matched_hold_pct,stop_net,target_net,other_net,stops,targets,others");
foreach (string data in plan.Data)
{
    IReadOnlyList<Bar> bars = Load(data);
    Parallel.ForEach(plan.Variants, new ParallelOptions { MaxDegreeOfParallelism = parallel }, variant =>
    {
        string row = Run(variant, data, bars);
        lock (output)
        {
            output.WriteLine(row);
            output.Flush();
        }
    });
}

return 0;

string Run(Variant variant, string data, IReadOnlyList<Bar> bars)
{
    using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "research" });
    engine.AddInstrument(instrument);
    engine.AddVenue(new SimulatedVenueConfig
    {
        Venue = TestData.Sim,
        AccountType = AccountType.Cash,
        StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
    });
    engine.AddData(bars.Cast<IData>());
    engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig
    {
        Document = DocumentJson.Deserialize(File.ReadAllText(variant.Document)),
        StrategyId = new StrategyId("RoundNumberPinbar-001"),
        ParameterOverrides = variant.Overrides,
    }));
    engine.Run();
    BacktestResult result = engine.GetResult();
    var usdt = result.Currencies.Single(c => c.Currency.ToString() == "USDT");

    // Holding the strategy's own average BTC position for the whole window, so skill is separated from exposure.
    decimal quantity = 0m, exposure = 0m, turnover = 0m, heldQuantity = 0m;
    int f = 0;
    var fills = result.Fills;
    foreach (Bar bar in bars)
    {
        while (f < fills.Count && fills[f].EventTime.Value <= bar.EventTime.Value)
        {
            decimal q = fills[f].LastQty.Value;
            turnover += q * fills[f].LastPx.Value;
            quantity += fills[f].Side == OrderSide.Buy ? q : -q;
            f++;
        }

        heldQuantity += quantity;
        exposure += quantity * bar.Close.Value;
    }

    decimal averageQuantity = heldQuantity / bars.Count;
    decimal matched = averageQuantity * (bars[^1].Close.Value - bars[0].Open.Value) - averageQuantity * bars[0].Open.Value * 0.001m;
    var closed = result.Positions.Where(p => p.TsClosed is not null).ToList();
    decimal Net(Func<string, bool> pick) => closed.Where(p => pick(p.ExitReason?.ToString() ?? "")).Sum(p => p.RealizedPnl.Amount);
    int Count(Func<string, bool> pick) => closed.Count(p => pick(p.ExitReason?.ToString() ?? ""));
    bool IsStop(string r) => r.Contains("stop", StringComparison.OrdinalIgnoreCase);
    bool IsTarget(string r) => r.Contains("target", StringComparison.OrdinalIgnoreCase) || r.Contains("limit", StringComparison.OrdinalIgnoreCase);
    bool IsOther(string r) => !IsStop(r) && !IsTarget(r);
    object[] cells =
    [
        variant.Name, data, F((bars[^1].Close.Value / bars[0].Open.Value - 1m) * 100m), F(usdt.ReturnPercent), F(usdt.MaxDrawdownPercent),
        F(usdt.TotalCommissions), F(usdt.TotalPnl + usdt.TotalCommissions), F(usdt.TotalPnl), F(turnover), result.Trades.ClosedPositions, result.Trades.Winners,
        F(usdt.ProfitFactor ?? 0m), F(exposure / bars.Count / 10_000m), F(matched / 10_000m),
        F(Net(IsStop)), F(Net(IsTarget)), F(Net(IsOther)), Count(IsStop), Count(IsTarget), Count(IsOther),
    ];
    return string.Join(',', cells);
}

string F(decimal value) => Math.Round(value, 4).ToString(inv);

// up | zero | down | regime | <centre> ":" seed [":" bars], or csv:<path>[:<from>:<to>] with unix-millisecond kline rows.
IReadOnlyList<Bar> Load(string spec)
{
    string[] p = spec.Split(':');
    if (p[0] != "csv")
    {
        return Generate(p[0], int.Parse(p[1], inv), p.Length > 2 ? int.Parse(p[2], inv) : 20_000);
    }

    long from = p.Length > 2 ? DateTimeOffset.Parse(p[2], inv, DateTimeStyles.AssumeUniversal).ToUnixTimeMilliseconds() : 0;
    long to = p.Length > 3 ? DateTimeOffset.Parse(p[3], inv, DateTimeStyles.AssumeUniversal).ToUnixTimeMilliseconds() : long.MaxValue;
    List<Bar> bars = [];
    foreach (string line in File.ReadLines(p[1]).Skip(1))
    {
        string[] c = line.Split(',');
        long close = long.Parse(c[0], inv);
        if (close <= from || close > to)
        {
            continue;
        }

        UnixNanos ts = UnixNanos.FromDateTimeOffset(DateTimeOffset.FromUnixTimeMilliseconds(close));
        decimal D(int i) => decimal.Parse(c[i], inv);
        bars.Add(new Bar(series, instrument.MakePrice(D(1)), instrument.MakePrice(D(2)), instrument.MakePrice(D(3)), instrument.MakePrice(D(4)), instrument.MakeQuantity(D(5)), ts, ts));
    }

    return bars;
}

// TestData.RandomWalkBars with its 0.48 centre made explicit: 0.48 drifts up, 0.50 has no drift, 0.52 drifts down; any other centre can be named.
// "regime" redraws the centre every 2,500 bars.
IReadOnlyList<Bar> Generate(string kind, int seed, int count)
{
    Random random = new(seed);
    Random regime = new(seed + 1_000_000);
    double centre = kind switch { "up" => 0.48, "zero" or "regime" => 0.50, "down" => 0.52, _ => double.Parse(kind, inv) };
    List<Bar> bars = new(count);
    decimal price = 50_000m;
    UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
    for (int i = 0; i < count; i++)
    {
        if (kind == "regime" && i % 2_500 == 0)
        {
            centre = 0.48 + 0.02 * regime.Next(3);
        }

        decimal open = price;
        decimal close = Math.Max(1m, open + (decimal)(random.NextDouble() - centre) * price * 0.002m);
        decimal high = Math.Max(open, close) + (decimal)random.NextDouble() * price * 0.001m;
        decimal low = Math.Min(open, close) - (decimal)random.NextDouble() * price * 0.001m;
        decimal volume = 1m + (decimal)random.NextDouble() * 10m;
        ts = ts.AddNanos(series.Spec.IntervalNanos);
        bars.Add(new Bar(series, instrument.MakePrice(open), instrument.MakePrice(high), instrument.MakePrice(low), instrument.MakePrice(close), instrument.MakeQuantity(volume), ts, ts));
        price = close;
    }

    return bars;
}

internal sealed record Variant(string Name, string Document, Dictionary<string, decimal>? Overrides);

internal sealed record Plan(List<Variant> Variants, List<string> Data);
