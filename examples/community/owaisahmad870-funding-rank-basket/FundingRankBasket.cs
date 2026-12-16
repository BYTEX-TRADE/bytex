using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Owaisahmad870.FundingRank;

public sealed class FundingRankPlugin : IPlugin
{
    public string Id => "owaisahmad870.funding-rank-basket";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        // The built-in bytex.importable provider resolves FundingRankBasket by name.
    }
}

public sealed record FundingRankBasketConfig : StrategyConfig
{
    /// <summary>One daily candle series per perpetual in the universe, all on one venue.</summary>
    public required IReadOnlyList<CandleSeries> Candles { get; init; }

    /// <summary>Contracts held on each side.</summary>
    public int PerSide { get; init; } = 6;

    /// <summary>Days of settled funding behind the ranking.</summary>
    public int LookbackDays { get; init; } = 7;

    /// <summary>Long plus short notional as a multiple of equity.</summary>
    public decimal GrossExposure { get; init; } = 1m;
}

/// <summary>
/// Every Monday, holds the perpetuals with the lowest average funding and shorts those with the highest, in equal
/// dollar amounts, so the basket collects the funding spread with little exposure to the market's direction.
/// </summary>
public sealed class FundingRankBasket : Strategy<FundingRankBasketConfig>
{
    // The Unix epoch was a Thursday; 1970-01-05 was the first Monday.
    private const long FirstMonday = 4 * UnixNanos.NanosPerDay;
    private const long Week = 7 * UnixNanos.NanosPerDay;

    private readonly Dictionary<MarketKey, List<FundingRateUpdate>> _funding = [];
    private readonly Dictionary<MarketKey, Bar> _lastBar = [];
    private UnixNanos _started;

    public FundingRankBasket(FundingRankBasketConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.PerSide, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.LookbackDays, 1);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.GrossExposure);
        if (config.Candles.Count < 2 * config.PerSide)
        {
            throw new ArgumentException("The universe needs at least two contracts for every one held per side.", nameof(config));
        }
    }

    protected override void OnStart()
    {
        _started = Clock.Timestamp;
        foreach (CandleSeries candles in Config.Candles)
        {
            _funding[candles.MarketKey] = [];
            SubscribeBars(candles);
            SubscribeFundingRates(candles.MarketKey);
        }

        ScheduleNext();
    }

    protected override void OnBar(Bar bar) => _lastBar[bar.CandleSeries.MarketKey] = bar;

    protected override void OnFundingRate(FundingRateUpdate update) => _funding[update.MarketKey].Add(update);

    protected override void OnStop()
    {
        foreach (CandleSeries candles in Config.Candles)
        {
            CloseAllPositions(candles.MarketKey);
        }
    }

    // One minute past midnight: Sunday's bar has closed and the midnight funding has settled on the old basket.
    private void ScheduleNext()
    {
        long offset = FirstMonday + UnixNanos.NanosPerMinute;
        long weeks = (Clock.Timestamp.Value - offset) / Week + 1;
        SetTimeAlert("rebalance", new UnixNanos(offset + weeks * Week), _ =>
        {
            Rebalance(Clock.Timestamp.FloorTo(UnixNanos.NanosPerDay));
            ScheduleNext();
        });
    }

    private void Rebalance(UnixNanos midnight)
    {
        UnixNanos from = midnight.AddNanos(-Config.LookbackDays * UnixNanos.NanosPerDay);
        if (from < _started)
        {
            return; // less than a full lookback has been seen
        }

        // A delisted contract stops printing bars, so it drops out of the ranking and its position is closed.
        List<(MarketKey Key, decimal Funding)> ranked = [];
        foreach ((MarketKey key, List<FundingRateUpdate> rates) in _funding)
        {
            // Venues stamp a settlement a few milliseconds late, so times are compared by the second.
            rates.RemoveAll(r => r.EventTime.FloorTo(UnixNanos.NanosPerSecond) < from);
            decimal[] settled = [.. rates.Where(r => r.EventTime.FloorTo(UnixNanos.NanosPerSecond) < midnight).Select(r => r.Rate)];
            if (settled.Length > 0 && _lastBar.TryGetValue(key, out Bar bar) && bar.EventTime == midnight)
            {
                ranked.Add((key, settled.Average()));
            }
        }

        if (ranked.Count < 2 * Config.PerSide)
        {
            Log.LogWarning("Only {Count} contracts can be ranked; the basket is left as it is", ranked.Count);
            return;
        }

        // Ties break on the key, so the same data always builds the same basket.
        ranked = [.. ranked.OrderBy(r => r.Funding).ThenBy(r => r.Key.Value, StringComparer.Ordinal)];
        decimal notional = Equity() * Config.GrossExposure / (2 * Config.PerSide);
        Dictionary<MarketKey, decimal> targets = [];
        foreach ((MarketKey key, _) in ranked.Take(Config.PerSide))
        {
            targets[key] = notional;
        }

        foreach ((MarketKey key, _) in ranked.TakeLast(Config.PerSide))
        {
            targets[key] = -notional;
        }

        // Positions that shrink go first, so their margin is free before others grow.
        IEnumerable<(Instrument Instrument, decimal Held, decimal Target)> changes = _funding.Keys
            .Where(_lastBar.ContainsKey)
            .Select(key =>
            {
                Instrument instrument = Cache.Instrument(key) ?? throw new InvalidOperationException($"No instrument for {key}.");
                decimal signed = targets.GetValueOrDefault(key) / _lastBar[key].Close.Value;
                decimal size = instrument.MakeQuantity(Math.Abs(signed)).Value;
                return (instrument, Portfolio.NetPosition(key), signed < 0m ? -size : size);
            })
            .OrderBy(c => Math.Abs(c.Item3) - Math.Abs(c.Item2) > 0m);
        foreach ((Instrument instrument, decimal held, decimal target) in changes.ToList())
        {
            decimal change = target - held;
            if (change != 0m)
            {
                SubmitOrder(OrderFactory.Market(instrument.Id, change > 0m ? OrderSide.Buy : OrderSide.Sell, instrument.MakeQuantity(Math.Abs(change))));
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
