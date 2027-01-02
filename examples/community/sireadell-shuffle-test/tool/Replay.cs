using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Data;

namespace Sireadell.ShuffleTest.Tool;

/// <summary>One fill as the Engine reported it.</summary>
public readonly record struct Fill(long At, bool IsBuy, decimal Quantity, decimal Price, decimal Fee);

/// <summary>One round trip from flat to flat.</summary>
/// <param name="EntryAt">Close time of the candle the first buy filled in.</param>
/// <param name="ExitAt">Close time of the candle the last sale filled in.</param>
/// <param name="Net">Proceeds less cost, after every fee.</param>
/// <param name="Risk">What the first stop would have cost, measured from the signal close and before fees.</param>
public readonly record struct Trade(long EntryAt, long ExitAt, decimal Net, decimal Risk)
{
    /// <summary>The result in units of the trade's own starting risk.</summary>
    public decimal Units => Net / Risk;
}

/// <summary>
/// A result rebuilt without the Engine's accounting: cash and coin from the fills alone, valued at each candle's close
/// from the catalog, and every trade's starting risk worked out again from the candles before it.
/// </summary>
public sealed class Replay
{
    private Replay()
    {
    }

    public required IReadOnlyList<Trade> Trades { get; init; }

    public required IReadOnlyList<decimal> Equity { get; init; }

    public required decimal StartingCash { get; init; }

    /// <summary>The coin's share of equity, averaged over every candle close.</summary>
    public required decimal AverageExposure { get; init; }

    /// <summary>The largest fall of equity from an earlier high, as a share of that high.</summary>
    public required decimal LargestFall { get; init; }

    public required bool EndsHolding { get; init; }

    public required int Fills { get; init; }

    public required int FillsOutsideCandle { get; init; }

    public required int CurvePoints { get; init; }

    public required decimal LargestCurveGap { get; init; }

    /// <summary>Trades that bought exactly the size the rule gives for the cash and candles of the moment.</summary>
    public required int SizesAsPlanned { get; init; }

    /// <summary>Trades that bought more than the rule gives. More than none means the settings read here are not the run's.</summary>
    public required int SizesTooLarge { get; init; }

    public decimal Return => (Equity[^1] / StartingCash) - 1m;

    /// <summary>True when the replay and the Engine tell the same story.</summary>
    public bool Agrees => CurvePoints > 0 && LargestCurveGap <= 0.01m && FillsOutsideCandle == 0 && SizesTooLarge == 0;

    public static IReadOnlyList<Bar> LoadBars(string catalog, CandleSeries series) =>
        new MarketArchive(catalog).BarsAsync(series).GetAwaiter().GetResult();

    /// <summary>Reads a result.json and replays it.</summary>
    public static Replay Load(string resultPath, IReadOnlyList<Bar> allBars, Instrument instrument, Settings settings)
    {
        ArgumentNullException.ThrowIfNull(allBars);
        ArgumentNullException.ThrowIfNull(instrument);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(resultPath));
        JsonElement root = document.RootElement;
        long start = root.GetProperty("backtestStart").GetInt64();
        long end = root.GetProperty("backtestEnd").GetInt64();
        List<Bar> bars = [.. allBars.Where(b => b.EventTime.Value >= start && b.EventTime.Value <= end)];
        if (bars.Count == 0)
        {
            throw new InvalidOperationException($"The catalog has no candles inside the period of {resultPath}.");
        }

        List<Fill> fills = [];
        foreach (JsonElement fill in root.GetProperty("fills").EnumerateArray())
        {
            string[] fee = fill.GetProperty("commission").GetString()!.Split(' ');
            if (fee[1] != instrument.QuoteCurrency.Code)
            {
                throw new InvalidOperationException($"A fee was paid in {fee[1]}. This replay is written for fees in {instrument.QuoteCurrency.Code}.");
            }

            fills.Add(new Fill(
                fill.GetProperty("eventTime").GetInt64(), fill.GetProperty("side").GetString() == "buy",
                Settings.Number(fill.GetProperty("lastQty")), Settings.Number(fill.GetProperty("lastPx")),
                decimal.Parse(fee[0], CultureInfo.InvariantCulture)));
        }

        Dictionary<long, decimal> curve = [];
        foreach (JsonElement point in root.GetProperty("equityCurves").GetProperty(instrument.QuoteCurrency.Code).EnumerateArray())
        {
            curve[point.GetProperty("timestamp").GetInt64()] = Settings.Number(point.GetProperty("equity"));
        }

        decimal cash = 0m;
        foreach (JsonElement entry in root.GetProperty("currencies").EnumerateArray())
        {
            if (entry.GetProperty("currency").GetString() == instrument.QuoteCurrency.Code)
            {
                cash = Settings.Number(entry.GetProperty("startingBalance"));
            }
        }

        return From(bars, fills, curve, cash, instrument, settings);
    }

    /// <summary>The replay itself, from plain values.</summary>
    public static Replay From(
        IReadOnlyList<Bar> bars, IReadOnlyList<Fill> fills, IReadOnlyDictionary<long, decimal> curve, decimal startingCash, Instrument instrument, Settings settings)
    {
        ArgumentNullException.ThrowIfNull(bars);
        ArgumentNullException.ThrowIfNull(fills);
        ArgumentNullException.ThrowIfNull(curve);
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(settings);

        List<Trade> trades = [];
        List<decimal> equity = [];
        decimal cash = startingCash;
        decimal coin = 0m;
        decimal exposure = 0m;
        decimal best = startingCash;
        decimal worst = 0m;
        decimal gap = 0m;
        int compared = 0;
        int inside = 0;
        int asPlanned = 0;
        int tooLarge = 0;
        int next = 0;

        // The trade being rebuilt.
        decimal cashBefore = 0m;
        decimal bought = 0m;
        decimal planned = 0m;
        decimal riskPerCoin = 0m;
        long entryAt = 0;

        for (int i = 0; i < bars.Count; i++)
        {
            Bar bar = bars[i];
            long at = bar.EventTime.Value;
            while (next < fills.Count && fills[next].At <= at)
            {
                Fill fill = fills[next++];
                if (fill.At == at && fill.Price >= bar.Low.Value && fill.Price <= bar.High.Value)
                {
                    inside++;
                }

                if (coin == 0m && fill.IsBuy)
                {
                    // The signal is the close of the candle before the one that filled the order.
                    if (i <= settings.Window)
                    {
                        throw new InvalidOperationException("A trade was opened before the first window was full. The candles are not the run's.");
                    }

                    decimal close = bars[i - 1].Close.Value;
                    double room = settings.Read(settings.ReturnsUpTo(bars, i - 1), bars[i - 1].EventTime.Value).Room;
                    riskPerCoin = close * ShuffleRule.DropFraction(room);
                    planned = instrument.MakeQuantity(ShuffleRule.Size(cash, close, room, settings.RiskFraction, settings.MaxExposure)).Value;
                    cashBefore = cash;
                    bought = 0m;
                    entryAt = at;
                }

                decimal signed = fill.IsBuy ? fill.Quantity : -fill.Quantity;
                bought += fill.IsBuy ? fill.Quantity : 0m;
                coin += signed;
                cash -= (signed * fill.Price) + fill.Fee;
                if (coin < 0m)
                {
                    throw new InvalidOperationException("The fills sell more than was bought.");
                }

                if (coin == 0m && !fill.IsBuy)
                {
                    trades.Add(new Trade(entryAt, at, cash - cashBefore, bought * riskPerCoin));
                    asPlanned += bought == planned ? 1 : 0;
                    tooLarge += bought > planned ? 1 : 0;
                }
            }

            decimal value = cash + (coin * bar.Close.Value);
            equity.Add(value);
            exposure += value > 0m ? coin * bar.Close.Value / value : 0m;
            best = Math.Max(best, value);
            worst = Math.Max(worst, (best - value) / best);
            if (curve.TryGetValue(at, out decimal engine))
            {
                compared++;
                gap = Math.Max(gap, Math.Abs(engine - value));
            }
        }

        return new Replay
        {
            Trades = trades,
            Equity = equity,
            StartingCash = startingCash,
            AverageExposure = exposure / bars.Count,
            LargestFall = worst,
            EndsHolding = coin > 0m,
            Fills = fills.Count,
            FillsOutsideCandle = fills.Count - inside,
            CurvePoints = compared,
            LargestCurveGap = gap,
            SizesAsPlanned = asPlanned,
            SizesTooLarge = tooLarge,
        };
    }
}
