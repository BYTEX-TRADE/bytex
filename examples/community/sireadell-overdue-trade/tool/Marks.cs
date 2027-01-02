namespace Sireadell.OverdueTrade.Tool;

/// <summary>Pass marks 2 and 3, from the six saved results: movement, none and bars, on each of the two coins.</summary>
internal static class Marks
{
    private const string Btc = "bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider";
    private const string Eth = "bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider";

    public static int Run(Dictionary<string, string> options)
    {
        string catalog = Program.Need(options, "catalog");
        (Performance Movement, Performance None, Performance Bars) btc = Coin(options, "btc", catalog, Btc);
        (Performance Movement, Performance None, Performance Bars) eth = Coin(options, "eth", catalog, Eth);

        bool second = Better(btc.Movement, btc.None) && Better(eth.Movement, eth.None);
        bool third = (Better(btc.Movement, btc.Bars) || Better(eth.Movement, eth.Bars))
            && btc.Movement.DrawdownPercent <= btc.Bars.DrawdownPercent
            && eth.Movement.DrawdownPercent <= eth.Bars.DrawdownPercent;
        Console.WriteLine($"{(second ? "PASS" : "FAIL")} mark 2: return / drawdown above no clock on both coins");
        Console.WriteLine($"{(third ? "PASS" : "FAIL")} mark 3: return / drawdown above the time stop on at least one coin, and drawdown not larger on either");
        return second && third ? 0 : 1;
    }

    private static bool Better(Performance a, Performance b) => a.Ratio is { } x && b.Ratio is { } y && x > y;

    private static (Performance Movement, Performance None, Performance Bars) Coin(Dictionary<string, string> options, string coin, string catalog, string series)
    {
        Performance Read(string clock)
        {
            Replay run = Replay.Load(Program.Need(options, $"{coin}-{clock}"), catalog, series);
            Performance p = Performance.Of(run.StartCash, run.Bars.Select(b => run.EngineCurve[b.EventTime.Value]));
            Console.WriteLine(FormattableString.Invariant(
                $"{coin} {clock,-8} return {p.ReturnPercent,8:0.00} %  max drawdown {p.DrawdownPercent,6:0.00} %  return / drawdown {p.Ratio:0.000}"));
            return p;
        }

        return (Read("movement"), Read("none"), Read("bars"));
    }
}
