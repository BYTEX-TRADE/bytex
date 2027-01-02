using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Data;

namespace Sireadell.ThreeTimesHindsight.Tool;

public sealed record SavedFill(long At, int Leg, decimal Change, decimal Price, decimal Fee);

public sealed record SavedFunding(long At, int Leg, decimal Rate, decimal Held, decimal Price, decimal Amount);

/// <summary>The account at one candle time, worked out from the fills and the payments.</summary>
public sealed record Point(long At, decimal Equity);

/// <summary>Where one coin's money came from.</summary>
public sealed class CoinSum
{
    public decimal Funding { get; set; }

    public decimal Fees { get; set; }

    /// <summary>Both legs' price moves together. For a hedged pair this is the change of the gap between the two prices.</summary>
    public decimal Prices { get; set; }
}

/// <summary>
/// A saved result replayed from its fills and the catalog, without the Engine's accounting. Leg 2i is the spot and
/// 2i + 1 the perpetual of coin i.
/// </summary>
public sealed class Replay
{
    public required string[] Codes { get; init; }

    public required decimal StartCash { get; init; }

    public required IReadOnlyList<SavedFill> Fills { get; init; }

    public required IReadOnlyList<Point> Points { get; init; }

    public required int FillsInside { get; init; }

    /// <summary>Fees that are not the rate of the instrument times the value of the fill.</summary>
    public required int WrongFees { get; init; }

    /// <summary>Payments of the catalog that the Engine booked differently from held x rate x last price, or not at all.</summary>
    public required int WrongFunding { get; init; }

    public required int Payments { get; init; }

    /// <summary>Payments that met the pair in another state than the rule wanted, and those with unequal legs.</summary>
    public required int OutOfStep { get; init; }

    public required int Unequal { get; init; }

    /// <summary>The most value without a counterpart that any payment met, as a share of equity.</summary>
    public required decimal MostUnmatched { get; init; }

    /// <summary>Largest value of all perpetuals together, and the largest net value of all legs, as shares of equity.</summary>
    public required decimal MostShort { get; init; }

    public required decimal MostNet { get; init; }

    /// <summary>Candle times at which the perpetuals together were worth more than the account.</summary>
    public required int AboveEquity { get; init; }

    public required IReadOnlyDictionary<(int Coin, int Year), CoinSum> Sums { get; init; }

    public required IReadOnlyDictionary<long, decimal> EngineCurve { get; init; }

    public required int Liquidations { get; init; }

    public required int Unfilled { get; init; }

    public static Replay Load(string resultPath, string catalog, SwitchRule rule, decimal fee)
    {
        using JsonDocument result = JsonDocument.Parse(File.ReadAllBytes(resultPath));
        JsonElement root = result.RootElement;
        string[] codes = [.. Coins.SetA.Concat(Coins.SetB).Where(c => Directory.Exists(catalog) && Has(root, c))];
        Dictionary<string, int> legs = new(StringComparer.Ordinal);
        for (int i = 0; i < codes.Length; i++)
        {
            legs[Coins.SpotKey(codes[i]).ToString()] = 2 * i;
            legs[Coins.PerpKey(codes[i]).ToString()] = (2 * i) + 1;
        }

        decimal cash = root.GetProperty("currencies").EnumerateArray().Where(c => c.GetProperty("currency").GetString() == "USDT").Sum(c => Number(c.GetProperty("startingBalance")));
        SavedFill[] fills = [.. root.GetProperty("fills").EnumerateArray().Select(f => new SavedFill(
            f.GetProperty("eventTime").GetInt64(), legs[f.GetProperty("marketKey").GetString()!],
            Number(f.GetProperty("lastQty")) * (f.GetProperty("side").GetString() == "buy" ? 1m : -1m),
            Number(f.GetProperty("lastPx")), Number(f.GetProperty("commission"))))];
        Dictionary<(long, int), SavedFunding> booked = root.GetProperty("funding").EnumerateArray().Select(f => new SavedFunding(
            f.GetProperty("timestamp").GetInt64(), legs[f.GetProperty("marketKey").GetString()!], Number(f.GetProperty("rate")),
            Number(f.GetProperty("quantity")), Number(f.GetProperty("price")), Number(f.GetProperty("amount")))).ToDictionary(f => (f.At, f.Leg));
        Dictionary<long, decimal> curve = [];
        foreach (JsonElement point in root.GetProperty("equityCurves").GetProperty("USDT").EnumerateArray())
        {
            curve[point.GetProperty("timestamp").GetInt64()] = Number(point.GetProperty("equity"));
        }

        int liquidations = root.GetProperty("liquidations").GetArrayLength();
        int unfilled = root.GetProperty("orders").EnumerateArray().Count(o => o.GetProperty("status").GetString() != "filled");
        Dictionary<long, Bar>[] candles = [.. Enumerable.Range(0, 2 * codes.Length).Select(leg => Bars(catalog, codes[leg / 2], leg % 2 == 1))];
        Ledger[] ledgers = [.. codes.Select(c =>
        {
            (long[] times, decimal[] rates) = Ledger.Read(catalog, c);
            return Ledger.Of(c, times, rates, rule, fee);
        })];
        return Walk(codes, cash, fills, booked, curve, candles, ledgers, rule, (fee - Coins.SwitchFee) / 2m, liquidations, unfilled);
    }

    private static Replay Walk(string[] codes, decimal cash, SavedFill[] fills, Dictionary<(long, int), SavedFunding> booked, Dictionary<long, decimal> curve, Dictionary<long, Bar>[] candles, Ledger[] ledgers, SwitchRule rule, decimal extra, int liquidations, int unfilled)
    {
        // The candles of a moment, then its payments: the order in which the Engine reads the lists of the run file.
        List<(long At, int Coin, int Index)> steps = [.. ledgers.SelectMany((l, coin) => l.Times.Select((at, i) => (at, coin, i)))];
        steps.AddRange(candles.SelectMany(c => c.Keys).Distinct().Select(at => (at, -1, 0)));
        steps.Sort((a, b) => a.At != b.At ? a.At.CompareTo(b.At) : (a.Coin >= 0).CompareTo(b.Coin >= 0));

        decimal start = cash;
        decimal[] held = new decimal[candles.Length];
        decimal[] close = new decimal[candles.Length];
        Dictionary<(int, int), CoinSum> sums = [];
        CoinSum Sum(int coin, long at)
        {
            (int, int) key = (coin, DateTimeOffset.FromUnixTimeMilliseconds((at / 1_000_000L) - 1).UtcDateTime.Year);
            return sums.TryGetValue(key, out CoinSum? found) ? found : sums[key] = new CoinSum();
        }

        List<Point> points = [];
        int next = 0, inside = 0, wrongFees = 0, wrongFunding = 0, payments = 0, outOfStep = 0, unequal = 0, found = 0, above = 0;
        decimal mostShort = 0m, mostNet = 0m, unmatched = 0m;
        foreach ((long at, int coin, int index) in steps)
        {
            if (coin >= 0)
            {
                int leg = (2 * coin) + 1;
                decimal amount = -held[leg] * ledgers[coin].Rates[index] * close[leg];
                payments++;
                outOfStep += ledgers[coin].On[index] == (held[2 * coin] != 0m) ? 0 : 1;
                unequal += rule == SwitchRule.CoinOnly || held[2 * coin] == -held[leg] ? 0 : 1;
                unmatched = rule == SwitchRule.CoinOnly || points.Count == 0 ? 0m : Math.Max(unmatched, Math.Abs(held[2 * coin] + held[leg]) * close[leg] / points[^1].Equity);
                if (booked.TryGetValue((at, leg), out SavedFunding? row))
                {
                    found++;
                    wrongFunding += Math.Abs(row.Amount - amount) <= 0.00000002m && row.Held == held[leg] ? 0 : 1;
                }
                else if (amount != 0m)
                {
                    wrongFunding++;
                }

                cash += amount;
                Sum(coin, at).Funding += amount;
                if (points.Count > 0 && points[^1].At == at)
                {
                    points[^1] = new Point(at, points[^1].Equity + amount);
                }

                continue;
            }

            for (; next < fills.Length && fills[next].At <= at; next++)
            {
                SavedFill fill = fills[next];
                Bar? candle = candles[fill.Leg].TryGetValue(fill.At, out Bar bar) ? bar : null;
                inside += candle is { } c && fill.Price >= c.Low.Value && fill.Price <= c.High.Value ? 1 : 0;
                decimal rate = fill.Leg % 2 == 0 ? Coins.Spot(codes[fill.Leg / 2], extra).TakerFee : Coins.Perp(codes[fill.Leg / 2], extra).TakerFee;
                decimal charge = Math.Abs(fill.Change) * fill.Price * rate;
                wrongFees += Math.Abs(charge - fill.Fee) <= 0.00000002m ? 0 : 1;
                CoinSum sum = Sum(fill.Leg / 2, at);

                // The holding moves from the last close to the fill price before it changes.
                sum.Prices += held[fill.Leg] * (fill.Price - close[fill.Leg]);
                close[fill.Leg] = fill.Price;
                held[fill.Leg] += fill.Change;
                cash -= (fill.Change * fill.Price) + fill.Fee;
                sum.Fees += fill.Fee;
            }

            for (int leg = 0; leg < held.Length; leg++)
            {
                if (candles[leg].TryGetValue(at, out Bar bar))
                {
                    if (held[leg] != 0m)
                    {
                        Sum(leg / 2, at).Prices += held[leg] * (bar.Close.Value - close[leg]);
                    }

                    close[leg] = bar.Close.Value;
                }
            }

            decimal net = 0m, shorts = 0m;
            for (int leg = 0; leg < held.Length; leg++)
            {
                net += held[leg] * close[leg];
                shorts -= leg % 2 == 1 ? held[leg] * close[leg] : 0m;
            }

            points.Add(new Point(at, cash + net));
            mostShort = Math.Max(mostShort, shorts / (cash + net));
            above += shorts > cash + net ? 1 : 0;
            mostNet = Math.Max(mostNet, Math.Abs(net) / (cash + net));
        }

        return new Replay
        {
            Codes = codes,
            StartCash = start,
            Fills = fills,
            Points = points,
            FillsInside = inside,
            WrongFees = wrongFees,
            WrongFunding = wrongFunding + booked.Count - found,
            Payments = payments,
            OutOfStep = outOfStep,
            Unequal = unequal,
            MostUnmatched = unmatched,
            MostShort = mostShort,
            MostNet = mostNet,
            AboveEquity = above,
            Sums = sums,
            EngineCurve = curve,
            Liquidations = liquidations,
            Unfilled = unfilled,
        };
    }

    private static bool Has(JsonElement root, string code)
    {
        string spot = Coins.SpotKey(code).ToString();
        return root.GetProperty("fills").EnumerateArray().Any(f => f.GetProperty("marketKey").GetString() == spot);
    }

    private static Dictionary<long, Bar> Bars(string catalog, string code, bool perp)
    {
        Dictionary<long, Bar> bars = [];
        IAsyncEnumerator<Bar> stream = new MarketArchive(catalog).StreamBarsAsync(Coins.Series(perp ? Coins.PerpKey(code) : Coins.SpotKey(code))).GetAsyncEnumerator();
        try
        {
            while (stream.MoveNextAsync().AsTask().GetAwaiter().GetResult())
            {
                bars[stream.Current.EventTime.Value] = stream.Current;
            }
        }
        finally
        {
            stream.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        return bars;
    }

    /// <summary>A number the Engine wrote as a number, as text, or as money ("39.99 USDT").</summary>
    private static decimal Number(JsonElement value) => decimal.Parse(
        value.ValueKind == JsonValueKind.String ? value.GetString()!.Split(' ')[0] : value.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture);
}
