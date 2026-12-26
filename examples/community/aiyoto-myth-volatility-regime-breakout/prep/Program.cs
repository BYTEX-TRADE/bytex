using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Bytex.Community.VolatilityRegimeBreakout.Prep;

/// <summary>
/// Deterministic multi-regime synthetic 1h BTCUSDT generator (zero external network/secrets).
/// Cycles through quiet compression, directional trend expansion, inter-bar gap shocks, and sideways chop
/// so reviewers can reproduce the exact Parquet archive and backtest result on any platform.
/// </summary>
public static class Program
{
    public const int DefaultBars = 4_320; // 180 days of 1h bars
    public const int DefaultSeed = 20261226;

    public static async Task<int> Main(string[] args)
    {
        string outDir = args.Length > 0 ? args[0] : "./catalog";
        int barsCount = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : DefaultBars;
        int seed = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : DefaultSeed;

        Instrument instrument = CreateBtcUsdt();
        CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
        IReadOnlyList<Bar> bars = GenerateMultiRegimeBars(instrument, series, barsCount, seed);

        if (Directory.Exists(outDir))
        {
            Directory.Delete(outDir, recursive: true);
        }

        MarketArchive archive = new(outDir);
        await archive.WriteInstrumentsAsync([instrument]);
        await archive.WriteBarsAsync(bars);

        string sha256 = ComputeCanonicalSha256(bars);
        Console.WriteLine(FormattableString.Invariant($"Wrote {bars.Count} bars for {series} to {Path.GetFullPath(outDir)}"));
        Console.WriteLine(FormattableString.Invariant($"Seed: {seed} | Canonical OHLCV SHA-256: {sha256}"));
        return 0;
    }

    public static CurrencyPair CreateBtcUsdt() => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("BTCUSDT"), new Venue("SIM")),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        PricePrecision = 2,
        SizePrecision = 6,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.000001m, 6),
        MinQuantity = new Quantity(0.0001m, 6),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    public static IReadOnlyList<Bar> GenerateMultiRegimeBars(
        Instrument instrument,
        CandleSeries series,
        int count = DefaultBars,
        int seed = DefaultSeed)
    {
        Random rng = new(seed);
        List<Bar> bars = new(count);
        decimal price = 60_000m;
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        long interval = series.Spec.IntervalNanos;

        // 720-bar (30-day) balanced multi-regime cycle repeated 6 times over 180 days:
        // [0..120)   Quiet compression (tight range, low vol, minimal gap)
        // [120..260) Clean bullish expansion (positive drift, orderly intraday bars, low jump share)
        // [260..340) Inter-bar gap / jump shock (large overnight-style gaps, choppy whipsaw)
        // [340..480) Bearish distribution / downtrend (negative drift, elevated volatility)
        // [480..600) Sideways range-bound chop (mean-reverting oscillation)
        // [600..720) Moderate recovery trend with realistic noise
        decimal chopAnchor = price;
        for (int i = 0; i < count; i++)
        {
            int phase = i % 720;
            decimal gapPct = 0m;
            decimal driftPct;
            decimal bodyVolPct;
            decimal wickVolPct;

            if (phase < 120)
            {
                driftPct = 0.00005m;
                bodyVolPct = 0.0030m;
                wickVolPct = 0.0020m;
            }
            else if (phase < 260)
            {
                driftPct = 0.0011m;
                bodyVolPct = 0.0062m;
                wickVolPct = 0.0038m;
            }
            else if (phase < 340)
            {
                // Pronounced inter-bar gaps dominate variance so Yang-Zhang JumpShare spikes > 0.65.
                decimal gapDir = rng.Next(0, 2) == 0 ? -1m : 1m;
                gapPct = gapDir * (0.014m + (decimal)rng.NextDouble() * 0.012m);
                driftPct = -0.0012m;
                bodyVolPct = 0.0055m;
                wickVolPct = 0.0035m;
            }
            else if (phase < 480)
            {
                driftPct = -0.0010m;
                bodyVolPct = 0.0072m;
                wickVolPct = 0.0045m;
            }
            else if (phase < 600)
            {
                if (phase == 480)
                {
                    chopAnchor = price;
                }

                decimal revert = (chopAnchor - price) / chopAnchor * 0.10m;
                driftPct = revert;
                bodyVolPct = 0.0065m;
                wickVolPct = 0.0045m;
            }
            else
            {
                driftPct = 0.0007m;
                bodyVolPct = 0.0058m;
                wickVolPct = 0.0035m;
            }

            decimal open = Math.Max(100m, price * (1m + gapPct));
            decimal noise = ((decimal)rng.NextDouble() - 0.5m) * 2m;
            decimal close = Math.Max(100m, open * (1m + driftPct + noise * bodyVolPct));
            decimal upperWick = (decimal)rng.NextDouble() * wickVolPct * open;
            decimal lowerWick = (decimal)rng.NextDouble() * wickVolPct * open;
            decimal high = Math.Max(open, close) + upperWick;
            decimal low = Math.Max(50m, Math.Min(open, close) - lowerWick);
            decimal volume = 15m + (decimal)rng.NextDouble() * 85m;

            ts = ts.AddNanos(interval);
            bars.Add(new Bar(
                series,
                instrument.MakePrice(open),
                instrument.MakePrice(high),
                instrument.MakePrice(low),
                instrument.MakePrice(close),
                instrument.MakeQuantity(volume),
                ts,
                ts));
            price = close;
        }

        return bars;
    }

    public static string ComputeCanonicalSha256(IReadOnlyList<Bar> bars)
    {
        using IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (Bar b in bars)
        {
            string line = FormattableString.Invariant(
                $"{b.EventTime.Value},{b.Open.Value},{b.High.Value},{b.Low.Value},{b.Close.Value},{b.Volume.Value}\n");
            hasher.AppendData(Encoding.UTF8.GetBytes(line));
        }

        return Convert.ToHexStringLower(hasher.GetCurrentHash());
    }
}
