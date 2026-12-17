using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Owaisahmad870.TrendVoteBasket;

public sealed class TrendVoteBasketPlugin : IPlugin
{
    public string Id => "owaisahmad870.trend-vote-basket";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        // The built-in bytex.importable provider resolves TrendVoteBasket by name.
    }
}

public sealed record TrendVoteBasketConfig : StrategyConfig
{
    /// <summary>One daily candle series per perpetual, all on one venue.</summary>
    public required IReadOnlyList<CandleSeries> Candles { get; init; }

    /// <summary>Each entry is one vote: is the price above or below where it was this many days ago?</summary>
    public IReadOnlyList<int> VoteDays { get; init; } = [30, 60, 90];

    /// <summary>Days behind the average absolute daily move that sizes a position.</summary>
    public int MoveDays { get; init; } = 30;

    /// <summary>What an average day's move in one coin should be worth, as a share of equity.</summary>
    public decimal DailyRisk { get; init; } = 0.0005m;
}

/// <summary>
/// Follows the trend of many perpetuals at once, each judged against its own past. A coin is bought when every vote says
/// up, shorted when every vote says down, and closed when most votes have turned against the position.
/// </summary>
public sealed class TrendVoteBasket : Strategy<TrendVoteBasketConfig>
{
    private readonly Dictionary<MarketKey, List<Bar>> _bars = [];
    private readonly int _history;

    public TrendVoteBasket(TrendVoteBasketConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MoveDays, 1);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.DailyRisk);
        if (config.Candles.Count == 0 || config.VoteDays.Count == 0 || config.VoteDays.Any(d => d < 1))
        {
            throw new ArgumentException("Give at least one candle series and one vote of a day or more.", nameof(config));
        }

        _history = Math.Max(config.VoteDays.Max(), config.MoveDays);
    }

    protected override void OnStart()
    {
        foreach (CandleSeries candles in Config.Candles)
        {
            _bars[candles.MarketKey] = [];
            SubscribeBars(candles);
        }

        ScheduleNext();
    }

    protected override void OnBar(Bar bar)
    {
        List<Bar> bars = _bars[bar.CandleSeries.MarketKey];
        bars.Add(bar);
        if (bars.Count > _history + 1)
        {
            bars.RemoveAt(0);
        }
    }

    protected override void OnStop()
    {
        foreach (CandleSeries candles in Config.Candles)
        {
            CloseAllPositions(candles.MarketKey);
        }
    }

    // One minute past midnight: every daily bar has closed and the midnight funding has settled.
    private void ScheduleNext()
    {
        UnixNanos next = Clock.Timestamp.AddNanos(-UnixNanos.NanosPerMinute).FloorTo(UnixNanos.NanosPerDay).AddNanos(UnixNanos.NanosPerDay + UnixNanos.NanosPerMinute);
        SetTimeAlert("daily", next, _ =>
        {
            Review(Clock.Timestamp.FloorTo(UnixNanos.NanosPerDay));
            ScheduleNext();
        });
    }

    private void Review(UnixNanos midnight)
    {
        decimal equity = Equity();
        List<(Instrument Instrument, OrderSide Side, decimal Size)> entries = [];
        foreach (CandleSeries candles in Config.Candles)
        {
            MarketKey key = candles.MarketKey;
            List<Bar> bars = _bars[key];
            decimal held = Portfolio.NetPosition(key);
            if (bars.Count == 0 || bars[^1].EventTime != midnight)
            {
                // A delisted contract stops printing bars.
                if (held != 0m)
                {
                    CloseAllPositions(key);
                }

                continue;
            }

            // A missing day would shift every lookback, so a coin with a gap waits until its history is whole again.
            if (bars.Count <= _history || bars[0].EventTime != midnight.AddNanos(-_history * UnixNanos.NanosPerDay))
            {
                continue;
            }

            decimal close = bars[^1].Close.Value;
            int up = Config.VoteDays.Count(d => close > bars[^(d + 1)].Close.Value);
            int down = Config.VoteDays.Count(d => close < bars[^(d + 1)].Close.Value);
            if (held != 0m)
            {
                if (2 * (held > 0m ? down : up) <= Config.VoteDays.Count)
                {
                    continue;
                }

                CloseAllPositions(key);
            }

            if (up == Config.VoteDays.Count || down == Config.VoteDays.Count)
            {
                // Calm coins get more money than wild ones, up to an equal share each. Positions are not trimmed afterwards.
                decimal move = Enumerable.Range(1, Config.MoveDays).Average(i => Math.Abs(bars[^i].Close.Value / bars[^(i + 1)].Close.Value - 1m));
                decimal share = Math.Min(1m, move == 0m ? 1m : Config.DailyRisk * Config.Candles.Count / move) / Config.Candles.Count;
                Instrument instrument = Cache.Instrument(key) ?? throw new InvalidOperationException($"No instrument for {key}.");
                entries.Add((instrument, up > 0 ? OrderSide.Buy : OrderSide.Sell, equity * share / close));
            }
        }

        // Entries go after every exit, so the margin they need is free.
        foreach ((Instrument instrument, OrderSide side, decimal size) in entries)
        {
            Quantity quantity = instrument.MakeQuantity(size);
            if (quantity.Value > 0m)
            {
                SubmitOrder(OrderFactory.Market(instrument.Id, side, quantity));
            }
        }
    }

    private decimal Equity()
    {
        Venue venue = Config.Candles[0].MarketKey.Venue;
        decimal balance = Portfolio.Account(venue)?.BalanceTotal(Currencies.USDT)?.Amount
            ?? throw new InvalidOperationException($"No USDT account at {venue}.");
        return balance + (Portfolio.UnrealizedPnls(venue).TryGetValue(Currencies.USDT, out Money open) ? open.Amount : 0m);
    }
}
