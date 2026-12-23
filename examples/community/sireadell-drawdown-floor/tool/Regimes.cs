using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Examples;

namespace Sireadell.DrawdownFloor.Tool;

/// <summary>
/// Three markets made from one run of the Engine's own sample generator: as generated (it drifts up), with that
/// drift divided out (flat), and played backwards (it drifts down). Nothing new is drawn at random; the seed decides
/// everything and the generator is <see cref="TestData.RandomWalkBars"/>, the one <c>write-sample-catalog</c> calls.
/// </summary>
public static class Regimes
{
    /// <summary>The generator's mean change per bar: (0.5 - 0.48) x 0.002 of the price.</summary>
    public const decimal DriftPerBar = 0.00004m;

    public const decimal StartPrice = 50_000m;

    public static readonly string[] Names = ["UP", "FLAT", "DOWN"];

    /// <summary>A spot BTC/USDT pair under another symbol, otherwise exactly <see cref="TestData.BtcUsdt"/>: 0.1 % fees, 0.01 tick, 0.000001 lot.</summary>
    public static CurrencyPair Pair(string symbol) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol(symbol), TestData.Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        PricePrecision = 2,
        SizePrecision = 6,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.000001m, 6),
        MinQuantity = new Quantity(0.00001m, 6),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    public static string Symbol(string regime, int seed) => $"{regime}{seed:00}";

    public static CandleSeries Series(Instrument instrument) => new(instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));

    /// <summary>The bars of one regime and seed.</summary>
    public static IReadOnlyList<Bar> Make(string regime, int seed, int count)
    {
        CurrencyPair pair = Pair(Symbol(regime, seed));
        CandleSeries series = Series(pair);
        IReadOnlyList<Bar> generated = TestData.RandomWalkBars(pair, series, count, StartPrice, seed);
        return regime switch
        {
            "UP" => generated,
            "FLAT" => Flatten(pair, generated),
            "DOWN" => Reverse(pair, generated),
            _ => throw new ArgumentException($"Unknown regime {regime}; expected UP, FLAT or DOWN.", nameof(regime)),
        };
    }

    /// <summary>
    /// Bar t scaled by (1 + drift)^-t, all four prices by the same factor so every bar stays a valid bar. Consecutive
    /// bars then meet with a 0.4 basis point step, the drift taken out at each bar boundary.
    /// </summary>
    public static IReadOnlyList<Bar> Flatten(Instrument instrument, IReadOnlyList<Bar> bars)
    {
        List<Bar> flat = new(bars.Count);
        decimal factor = 1m;
        decimal step = 1m / (1m + DriftPerBar);
        foreach (Bar bar in bars)
        {
            factor *= step;
            flat.Add(Scale(instrument, bar, factor, bar.EventTime));
        }

        return flat;
    }

    /// <summary>
    /// The bars in reverse order, each with its open and close swapped and its high and low kept, so the path is the
    /// same path walked the other way; then scaled so the first open is the start price, and stamped forward in time.
    /// </summary>
    public static IReadOnlyList<Bar> Reverse(Instrument instrument, IReadOnlyList<Bar> bars)
    {
        List<Bar> back = new(bars.Count);
        decimal factor = StartPrice / bars[^1].Close.Value;
        for (int i = 0; i < bars.Count; i++)
        {
            Bar source = bars[bars.Count - 1 - i];
            Bar swapped = source with { Open = source.Close, Close = source.Open };
            back.Add(Scale(instrument, swapped, factor, bars[i].EventTime));
        }

        return back;
    }

    private static Bar Scale(Instrument instrument, Bar bar, decimal factor, UnixNanos at) => new(
        bar.CandleSeries,
        instrument.MakePrice(bar.Open.Value * factor),
        instrument.MakePrice(bar.High.Value * factor),
        instrument.MakePrice(bar.Low.Value * factor),
        instrument.MakePrice(bar.Close.Value * factor),
        bar.Volume,
        at,
        at);
}
