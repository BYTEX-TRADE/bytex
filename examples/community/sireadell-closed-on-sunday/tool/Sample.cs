using Bytex.Core.Model.Instruments;
using Bytex.Data;

namespace Sireadell.ClosedOnSunday.Tool;

/// <summary>
/// Made-up candles for the markets, so the package runs without a network connection. A third of each weekend's move is
/// taken back on Monday morning, because the generator is written that way. They say nothing about real markets.
/// </summary>
public static class Sample
{
    /// <summary>Monday, 1 January 2018.</summary>
    public static readonly long Start = Markets.Of(new DateTime(2018, 1, 1, 0, 0, 0, DateTimeKind.Utc));

    public static int Run(Dictionary<string, string> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        MarketArchive catalog = Markets.NewCatalog(Program.Need(options, "catalog"));
        int weeks = Program.Number(options, "weeks", 110);
        int seed = Program.Number(options, "seed", 1);
        string[] symbols = Markets.Set(options.GetValueOrDefault("set", "main"));
        for (int i = 0; i < symbols.Length; i++)
        {
            CurrencyPair pair = Pair(symbols[i]);
            catalog.WriteInstrumentsAsync([pair]).GetAwaiter().GetResult();
            catalog.WriteBarsAsync([.. Data(weeks, seed + i).Select(c => Markets.ToBar(pair, c))]).GetAwaiter().GetResult();
        }

        Program.Print($"{weeks} made-up weeks of {symbols.Length} markets written to {catalog.RootPath}");
        return 0;
    }

    public static CurrencyPair Pair(string symbol) => Markets.Pair(symbol, 5, 2);

    public static List<HourCandle> Data(int weeks, int seed)
    {
        Random random = new(seed);
        double height = 0.0, friday = 0.0;
        List<HourCandle> candles = [];
        for (int hour = 0; hour < weeks * 168; hour++)
        {
            // Monday 00:00 is hour 0 of the week. Friday 21:00 is 117 and Sunday 21:00 is 165.
            int at = hour % 168;
            friday = at == 117 ? height : friday;
            double before = height;
            height += 0.002 * (random.NextDouble() - 0.5);
            height -= hour >= 168 && at < 9 ? 0.04 * (height - friday) : 0.0;
            candles.Add(Candle(Start + hour, Price(before), Price(height)));
        }

        return candles;
    }

    public static HourCandle Candle(long start, decimal open, decimal close, decimal volume = 1_000_000m) =>
        new(start, open, Math.Max(open, close), Math.Min(open, close), close, volume, (5, 2));

    private static decimal Price(double height) => Math.Round((decimal)(5.0 * Math.Exp(height)), 5);
}
