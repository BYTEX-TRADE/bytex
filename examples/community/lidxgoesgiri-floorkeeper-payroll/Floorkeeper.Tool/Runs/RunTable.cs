using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Data;
using Floorkeeper.Strategies;

namespace Floorkeeper.Tool.Runs;

/// <summary>
/// Starts one run in every month, with the guard and without it, on the Engine and in this process. All it knows of a strategy is
/// that it has a <c>guard</c> setting.
/// </summary>
internal static class RunTable
{
    /// <summary>
    /// The names of the columns. The Engine counts what a cash account is charged as a loss. Its charges are payments, such as wages, so
    /// there is one more column for the drawdown without them.
    /// </summary>
    public static string Header(bool isCash) =>
        "coin,opened,setting,liquidated_at,below_zero_at,ending_balance,orders,short_cuts,coin_sales,refused,funding,charges,max_drawdown_percent,"
        + (isCash ? "drawdown_without_charges_percent," : "")
        + "open_at_end,failure";

    /// <summary>Two rows per month, in the order of the months.</summary>
    /// <param name="all">The coin and its archive, from the first month a run starts in to the last month with prices for one.</param>
    /// <param name="to">The last month a run starts in.</param>
    /// <param name="months">How long a run is.</param>
    /// <param name="hasLeft">Whether the coin has left the venue. Then a run can be longer than its prices.</param>
    /// <param name="parallel">How many months are worked on at once.</param>
    public static async Task<IReadOnlyList<string>> RowsAsync(RunFile all, DateOnly to, int months, bool hasLeft, int parallel)
    {
        RunFile[] runs = [.. all.Months.TakeWhile(month => month <= to).Select(month => all.ForMonths(all.Symbol, month, months, all.Archive))];
        HashSet<UnixNanos> hours = await SharedHoursAsync(all);
        // An archive can also stop early because it was made for a shorter table. Then it has nothing of the last month.
        bool isWhole = hours.Contains(all.ForMonths(all.Symbol, all.Months.Last(), 1, all.Archive).Start);
        UnixNanos last = hasLeft && isWhole ? hours.Max() : all.End;
        string[][] rows = new string[runs.Length][];
        await Parallel.ForAsync(0, runs.Length, new ParallelOptions { MaxDegreeOfParallelism = parallel }, async (i, _) => rows[i] = await PairAsync(runs[i], hours, last));
        return [.. rows.SelectMany(pair => pair)];
    }

    /// <summary>Whether a run failed or had an order refused. A failed run has no count of refused orders at all.</summary>
    public static bool IsWrong(string row) => row.Split(',')[9] != "0";

    private static async Task<string[]> PairAsync(RunFile run, HashSet<UnixNanos> hours, UnixNanos last)
    {
        UnixNanos end = run.End < last ? run.End : last;
        string key = $"{run.Symbol[..^"USDT".Length]},{run.Months.First().ToString("yyyy-MM", CultureInfo.InvariantCulture)}";
        // The Engine runs on whatever prices there are and does not say that some are missing at either end.
        if (!hours.Contains(run.Start) || !hours.Contains(end))
        {
            return [Failed($"{key},guard", "data", run.IsCash), Failed($"{key},none", "data", run.IsCash)];
        }

        IReadOnlyList<BacktestBatchRun> closed = await RunAsync(run.Config);
        // The Engine fails a run whose positions are too large to close on the volume of the last bar. It can still say what they are worth.
        IReadOnlyList<BacktestBatchRun> open = closed.All(pair => pair.Result is not null) ? closed : await RunAsync(run.Config with { ClosePositionsAtEnd = false });
        return [Row($"{key},guard", closed[0], open[0], run, end), Row($"{key},none", closed[1], open[1], run, end)];
    }

    /// <summary>The run with the guard and the run without it.</summary>
    private static async Task<IReadOnlyList<BacktestBatchRun>> RunAsync(BacktestRunConfig config)
    {
        PluginRegistry plugins = new();
        plugins.AddPlugin(new FloorkeeperPlugin());
        BacktestBatch batch = await new BacktestNode(plugins).RunBatchAsync(new BacktestBatchConfig
        {
            Run = config,
            Sweeps = [new BacktestSweep { Path = "guard", Values = ["true", "false"] }],
        });
        return batch.Runs;
    }

    /// <summary>When a bar closes in every market of the run.</summary>
    private static async Task<HashSet<UnixNanos>> SharedHoursAsync(RunFile run)
    {
        MarketArchive archive = new(run.Archive);
        List<UnixNanos> closes = [];
        CandleSeries[] markets = [.. run.Feeds.Select(feed => feed.Bars).OfType<CandleSeries>()];
        foreach (CandleSeries market in markets)
        {
            closes.AddRange((await archive.BarsAsync(market)).Select(bar => bar.EventTime));
        }

        return [.. closes.CountBy(time => time).Where(hour => hour.Value == markets.Length).Select(hour => hour.Key)];
    }

    private static string Row(string key, BacktestBatchRun closed, BacktestBatchRun open, RunFile run, UnixNanos lastPrice)
    {
        if ((closed.Result ?? open.Result) is not { } result)
        {
            return Failed(key, closed.Failure!, run.IsCash);
        }

        // The money comes first. After it a cash account lists its coin, which is already in the equity of the money.
        CurrencyStatistics money = result.Currencies[0];
        UnixNanos? liquidated = result.Liquidations.FirstOrDefault()?.Timestamp;
        IReadOnlyList<EquityPoint> equity = result.EquityCurves[money.Currency];
        // A cash account pays its monthly charge from its money: if that is not enough, the coin beside it does not help. The charge comes
        // before any trade of the same hour, so the first balance of that hour is what it left. What falls due after the last price is taken
        // when the run ends, together with the sale of the coin: then the two count together.
        IEnumerable<UnixNanos> unpaid = run.IsCash
            ? result.ModuleCharges.Where(charge => charge.Timestamp <= lastPrice).Select(charge => result.Accounts.First(row => row.Timestamp == charge.Timestamp && row.Currency == money.Currency))
                .Where(row => row.Total < 0m).Select(row => row.Timestamp)
            : [];
        UnixNanos? belowZero = equity.Where(point => point.Equity < 0m).Select(point => point.Timestamp).Concat(unpaid).Order().Cast<UnixNanos?>().FirstOrDefault();
        // What the venue sells in a liquidation, and what is closed when the run ends, are not decisions of the strategy.
        OrderReportRow[] decided = [.. result.Orders.Where(order => order.CreatedTime < (liquidated ?? run.End))];
        string drawdown = Text(money.MaxDrawdownPercent);
        return string.Join(
            ',',
            key,
            Text(liquidated),
            Text(belowZero),
            Text(equity[^1].Equity),
            result.TotalOrders.ToString(CultureInfo.InvariantCulture),
            Count(decided, order => IsPerp(order) && order.Side == OrderSide.Buy),
            Count(decided, order => !IsPerp(order) && order.Side == OrderSide.Sell),
            Count(result.Orders, order => order.Status is OrderStatus.Denied or OrderStatus.Rejected),
            Text(result.Funding.Sum(payment => payment.Amount)),
            Text(result.ModuleCharges.Sum(charge => charge.Amount)),
            run.IsCash ? $"{drawdown},{Text(DrawdownWithoutCharges(money.StartingBalance, equity, result.ModuleCharges))}" : drawdown,
            closed.Result is null ? "yes" : "",
            "");
    }

    /// <summary>Measured as the Engine measures its own, from the highest value so far, with everything that has been charged counted back in.</summary>
    private static decimal DrawdownWithoutCharges(decimal startingBalance, IReadOnlyList<EquityPoint> equity, IReadOnlyList<ModuleChargeReportRow> charges)
    {
        decimal peak = startingBalance, deepest = 0m;
        foreach (EquityPoint point in equity)
        {
            decimal worth = point.Equity - charges.Where(charge => charge.Timestamp <= point.Timestamp).Sum(charge => charge.Amount);
            peak = Math.Max(peak, worth);
            deepest = Math.Max(deepest, (peak - worth) / peak);
        }

        return deepest * 100m;
    }

    private static string Failed(string key, string reason, bool isCash) =>
        $"{key},,,,,,,,,,,,{(isCash ? "," : "")}{reason.ReplaceLineEndings(" ").Replace(',', ';')}";

    private static bool IsPerp(OrderReportRow order) => new Feed(order.MarketKey, null).IsPerp;

    private static string Count(IEnumerable<OrderReportRow> orders, Func<OrderReportRow, bool> which) => orders.Count(which).ToString(CultureInfo.InvariantCulture);

    private static string Text(UnixNanos? time) => time?.ToDateTimeUtc().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) ?? "";

    private static string Text(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);
}
