using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;

namespace Sireadell.ShuffleTest.Tool;

/// <summary>Replays one saved result and says whether it agrees with the Engine.</summary>
internal static class Check
{
    public static int Run(Dictionary<string, string> options)
    {
        using JsonDocument config = JsonDocument.Parse(File.ReadAllText(Program.Required(options, "config")));
        (IReadOnlyList<Bar> bars, Instrument pair, Settings settings) = Inputs(config.RootElement, options);
        Replay replay = Replay.Load(Program.Required(options, "result"), bars, pair, settings);
        Print(replay);
        return replay.Agrees ? 0 : 1;
    }

    /// <summary>What a run configuration says about its candles, its market and its settings.</summary>
    internal static (IReadOnlyList<Bar> Bars, Instrument Pair, Settings Settings) Inputs(JsonElement run, Dictionary<string, string> options)
    {
        JsonElement data = run.GetProperty("data")[0];
        string catalog = options.GetValueOrDefault("catalog") ?? data.GetProperty("catalogPath").GetString()!;
        CandleSeries series = CandleSeries.Parse(data.GetProperty("candleSeries").GetString()!);
        Instrument pair = Pair(series.MarketKey);
        Settings settings = new Settings().With(run.GetProperty("strategies")[0].GetProperty("payload"));
        return (Replay.LoadBars(catalog, series), pair, settings);
    }

    internal static void Print(Replay replay)
    {
        int unlike = replay.Trades.Count - replay.SizesAsPlanned;
        Console.WriteLine(Program.Text($"{replay.Equity.Count} candles, {replay.Fills} fills, {replay.Trades.Count} closed trades{(replay.EndsHolding ? " and one still open" : string.Empty)}, return {100m * replay.Return:0.00} %, largest fall {100m * replay.LargestFall:0.00} %, average exposure {100m * replay.AverageExposure:0.0} %"));
        Console.WriteLine(Program.Text($"{Word(replay.CurvePoints > 0 && replay.LargestCurveGap <= 0.01m)} equity curve: {replay.CurvePoints} points compared, largest gap {replay.LargestCurveGap:0.########}"));
        Console.WriteLine(Program.Text($"{Word(replay.FillsOutsideCandle == 0)} fills inside their candle: {replay.Fills - replay.FillsOutsideCandle} of {replay.Fills}"));
        Console.WriteLine(Program.Text($"{Word(replay.SizesTooLarge == 0)} trade sizes: {replay.SizesAsPlanned} exactly as the rule gives, {unlike - replay.SizesTooLarge} smaller (part filled), {replay.SizesTooLarge} larger"));
    }

    internal static string Word(bool passed) => passed ? "PASS" : "FAIL";

    private static CurrencyPair Pair(MarketKey key) =>
        key.Venue.Value == "BINANCE" ? Binance.Pair(key.Symbol.Value) : Bytex.Examples.TestData.BtcUsdt(key.Venue);
}
