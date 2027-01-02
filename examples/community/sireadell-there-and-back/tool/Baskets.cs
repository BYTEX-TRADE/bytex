using System.Globalization;
using System.Text;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using static Sireadell.ThereAndBack.Tool.Program;

namespace Sireadell.ThereAndBack.Tool;

/// <summary>
/// Many baskets of ten coins drawn at random from the forty largest, each run by the rule and left untouched. They run in
/// the replay, and the first ones also in the Engine, to show that both give the same account on every day.
/// </summary>
internal static class Baskets
{
    private const int Pool = 40;
    private const int Size = 10;

    public static int Run(Dictionary<string, string> options)
    {
        string catalog = Need(options, "catalog");
        string[] coins = Ranking.Top(Need(options, "list"), Pool);
        Market market = Market.Read(catalog, coins);
        int count = Number(options, "count", 500);
        int engine = Number(options, "engine", 10);
        int[][] draws = Draw(count, Number(options, "seed", 20240101));
        Plan rule = new();
        Plan never = rule with { Trigger = "never" };

        decimal widest = 0m;
        for (int i = 0; i < engine; i++)
        {
            Market part = market.Only(draws[i]);
            foreach (Plan plan in new[] { rule, never })
            {
                decimal[] engineCurve = InEngine(catalog, part, plan);
                widest = Math.Max(widest, engineCurve.Zip(Replica.Run(part, plan).Equity, (a, b) => Math.Abs(a - b)).Max());
            }
        }

        bool same = Say(engine >= 10 && widest <= 0.01m, $"the replay equals the Engine on the first {engine} baskets, rule and untouched, on each of {market.Days.Length} days (largest gap {widest:0.00000000} USDT)");

        string[] rows = new string[count];
        decimal[] closest = new decimal[count];
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 2 }, i =>
        {
            Market part = market.Only(draws[i]);
            Replica mine = Replica.Run(part, rule);
            Performance a = mine.Performance(rule.Balance);
            Performance b = Replica.Run(part, never).Performance(rule.Balance);
            decimal steps = (decimal)Math.Pow(1.01, mine.Banked.Count - 1);
            closest[i] = Math.Min(mine.Growing.Min(), mine.Equity[^1] / (rule.Balance * mine.Banked[0].Kept * mine.Floor[^1] * steps));
            rows[i] = string.Create(CultureInfo.InvariantCulture, $"{i + 1},{string.Join(' ', part.Coins)},{part.Close[^1].Count(p => p == 0m)},{mine.Banked.Count - 1},{100_000m * a.Multiple:0.00},{a.Drawdown:0.000000},{100_000m * b.Multiple:0.00},{b.Drawdown:0.000000},{mine.Cut}");
        });
        same &= Say(closest.Min() >= 0.9999m, $"the promise holds in all {count} baskets (closest {100m * (closest.Min() - 1m):0.0000} %)");
        File.WriteAllText(Need(options, "csv"), "basket,coins,markets_ended,rebalances,rule_final,rule_drawdown,untouched_final,untouched_drawdown,orders_cut\n" + new StringBuilder().AppendJoin('\n', rows).Append('\n'));
        Summary([.. Read(Need(options, "csv"))]);
        return same ? 0 : 1;
    }

    internal static IEnumerable<(Performance Rule, Performance Untouched, int Ended)> Read(string csv)
    {
        static decimal Value(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        return File.ReadAllLines(csv).Skip(1).Select(l => l.Split(',')).Select(f => (
            new Performance(Value(f[4]) / 100_000m, Value(f[5])), new Performance(Value(f[6]) / 100_000m, Value(f[7])), int.Parse(f[2], CultureInfo.InvariantCulture)));
    }

    private static void Summary((Performance Rule, Performance Untouched, int Ended)[] all)
    {
        decimal Share(Func<(Performance Rule, Performance Untouched, int Ended), bool> test) => 100m * all.Count(test) / all.Length;
        static decimal Middle(IEnumerable<decimal> values) => values.Order().ToArray() is var v ? (v[(v.Length - 1) / 2] + v[v.Length / 2]) / 2m : 0m;
        Print($"{all.Length} baskets, {all.Sum(b => b.Ended)} markets ended inside them");
        Print($"rule       middle return {Middle(all.Select(b => b.Rule.ReturnPercent)),7:0.0} %, middle max drawdown {Middle(all.Select(b => b.Rule.DrawdownPercent)):0.0} %, ended above its start in {Share(b => b.Rule.Multiple > 1m):0.0} %");
        Print($"untouched  middle return {Middle(all.Select(b => b.Untouched.ReturnPercent)),7:0.0} %, middle max drawdown {Middle(all.Select(b => b.Untouched.DrawdownPercent)):0.0} %, ended above its start in {Share(b => b.Untouched.Multiple > 1m):0.0} %");
        Print($"the rule ends higher in {Share(b => b.Rule.Multiple > b.Untouched.Multiple):0.0} %, falls less in {Share(b => b.Rule.Drawdown < b.Untouched.Drawdown):0.0} %, is better for its drawdown in {Share(b => b.Rule.Beats(b.Untouched)):0.0} %");
    }

    /// <summary>Draws without putting back, in one fixed order for one seed.</summary>
    private static int[][] Draw(int count, int seed)
    {
        Random random = new(seed);
        return [.. Enumerable.Range(0, count).Select(_ =>
        {
            int[] all = [.. Enumerable.Range(0, Pool)];
            for (int i = 0; i < Size; i++)
            {
                int j = random.Next(i, Pool);
                (all[i], all[j]) = (all[j], all[i]);
            }

            return all[..Size];
        })];
    }

    /// <summary>The account at each of the market's days, by the strategy in the Engine.</summary>
    internal static decimal[] InEngine(string catalog, Market market, Plan plan)
    {
        MarketArchive archive = new(catalog);
        using BacktestEngine engine = new(new BacktestEngineConfig());
        List<IData> data = [];
        foreach (string coin in market.Coins)
        {
            engine.AddInstrument(archive.Instrument(Binance.Key(coin))!);
            data.AddRange(archive.BarsAsync(Binance.Series(coin)).GetAwaiter().GetResult().Cast<IData>());
        }

        return InEngine(engine, data, market, plan, out _);
    }

    internal static decimal[] InEngine(BacktestEngine engine, IEnumerable<IData> data, Market market, Plan plan, out BacktestResult result)
    {
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance.Venue,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(plan.Balance, Currencies.USDT)],
            FeeModel = new PercentFeeModel(plan.Cost),
        });
        engine.AddData(data.OrderBy(d => d.EventTime.Value));
        engine.AddStrategy(new BasketStrategy(new BasketConfig
        {
            StrategyId = new StrategyId("ThereAndBack-001"),
            Coins = market.Coins,
            Split = Enum.Parse<Split>(plan.Split, ignoreCase: true),
            Trigger = Enum.Parse<Trigger>(plan.Trigger, ignoreCase: true),
            MinHarvest = plan.MinHarvest,
            EveryDays = plan.EveryDays,
            Cost = plan.Cost,
            MinOrder = plan.MinOrder,
        }));
        engine.Run();
        result = engine.GetResult();
        Dictionary<long, decimal> curve = [];
        foreach (EquityPoint point in result.EquityCurves[Currencies.USDT])
        {
            curve[point.Timestamp.Value] = point.Equity;
        }

        return [.. market.Days.Select(d => curve[d])];
    }
}
