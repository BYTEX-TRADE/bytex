using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Owaisahmad870.SpotPerpCarry;

public sealed class SpotPerpCarryPlugin : IPlugin
{
    public string Id => "owaisahmad870.spot-perp-carry";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        // The built-in bytex.importable provider resolves SpotPerpCarry by name.
    }
}

/// <summary>A coin's spot market and its perpetual, as daily candles on one venue.</summary>
public sealed record CarryPair
{
    public required CandleSeries Spot { get; init; }

    public required CandleSeries Perpetual { get; init; }

    /// <summary>Spot coins behind one contract: 1000 for a contract such as 1000SHIB.</summary>
    public decimal CoinsPerContract { get; init; } = 1m;
}

public sealed record SpotPerpCarryConfig : StrategyConfig
{
    public required IReadOnlyList<CarryPair> Pairs { get; init; }

    /// <summary>Most pairs held at once.</summary>
    public int MaxPairs { get; init; } = 10;

    /// <summary>Size of each leg of a new pair, as a share of equity.</summary>
    public decimal LegShare { get; init; } = 0.08m;

    /// <summary>What opening and closing both legs costs, as a share of one leg.</summary>
    public decimal RoundTripCost { get; init; } = 0.003m;

    /// <summary>A pair is opened only if funding at last week's rate would repay its cost within this many weeks.</summary>
    public int PaybackWeeks { get; init; } = 4;
}

/// <summary>
/// Buys a coin and shorts the same amount of its perpetual, so price moves cancel and what is left is the funding that
/// longs pay shorts. A pair is opened when its funding would repay the fees within a month and closed when it turns negative.
/// </summary>
public sealed class SpotPerpCarry : Strategy<SpotPerpCarryConfig>
{
    private const long Week = 7 * UnixNanos.NanosPerDay;

    private readonly Dictionary<MarketKey, List<FundingRateUpdate>> _funding = [];
    private readonly Dictionary<MarketKey, Bar> _lastBar = [];
    private UnixNanos _started;

    public SpotPerpCarry(SpotPerpCarryConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MaxPairs, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.PaybackWeeks, 1);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.LegShare);
        ArgumentOutOfRangeException.ThrowIfNegative(config.RoundTripCost);
        if (config.Pairs.Count == 0 || config.Pairs.Any(p => p.CoinsPerContract <= 0m))
        {
            throw new ArgumentException("Give at least one pair, each with a positive number of coins per contract.", nameof(config));
        }
    }

    protected override void OnStart()
    {
        _started = Clock.Timestamp;
        foreach (CarryPair pair in Config.Pairs)
        {
            _funding[pair.Perpetual.MarketKey] = [];
            SubscribeBars(pair.Spot);
            SubscribeBars(pair.Perpetual);
            SubscribeFundingRates(pair.Perpetual.MarketKey);
        }

        ScheduleNext();
    }

    protected override void OnBar(Bar bar) => _lastBar[bar.CandleSeries.MarketKey] = bar;

    protected override void OnFundingRate(FundingRateUpdate update) => _funding[update.MarketKey].Add(update);

    protected override void OnStop()
    {
        foreach (CarryPair pair in Config.Pairs)
        {
            Close(pair);
        }
    }

    // One minute past midnight: both daily bars have closed and the midnight funding has settled.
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
        // The Unix epoch was a Thursday, so Mondays are four days into an epoch week.
        UnixNanos from = midnight.AddNanos(-Week);
        bool decide = midnight.Value % Week == 4 * UnixNanos.NanosPerDay && from >= _started;
        List<(CarryPair Pair, decimal Funding)> candidates = [];
        int held = 0;
        foreach (CarryPair pair in Config.Pairs)
        {
            // Venues stamp a settlement a few milliseconds late, so times are compared by the second.
            List<FundingRateUpdate> rates = _funding[pair.Perpetual.MarketKey];
            rates.RemoveAll(r => r.EventTime.FloorTo(UnixNanos.NanosPerSecond) < from);
            decimal week = rates.Where(r => r.EventTime.FloorTo(UnixNanos.NanosPerSecond) < midnight).Sum(r => r.Rate);
            bool trading = Printed(pair.Spot, midnight) && Printed(pair.Perpetual, midnight);
            decimal spot = Portfolio.NetPosition(pair.Spot.MarketKey);
            decimal contracts = Portfolio.NetPosition(pair.Perpetual.MarketKey);
            if (spot == 0m && contracts == 0m)
            {
                if (decide && trading && week * Config.PaybackWeeks > Config.RoundTripCost)
                {
                    candidates.Add((pair, week));
                }
            }
            else if (!trading || spot != -contracts * pair.CoinsPerContract || (decide && week < 0m))
            {
                // A leg that stopped trading or was not filled leaves the other one unhedged, so that cannot wait for Monday.
                Close(pair);
            }
            else
            {
                held++;
            }
        }

        // Ties break on the key, so the same data always opens the same pairs.
        decimal leg = Equity() * Config.LegShare;
        foreach ((CarryPair pair, _) in candidates
            .OrderByDescending(c => c.Funding)
            .ThenBy(c => c.Pair.Perpetual.MarketKey.Value, StringComparer.Ordinal)
            .Take(Math.Max(0, Config.MaxPairs - held)))
        {
            Open(pair, leg);
        }
    }

    private bool Printed(CandleSeries candles, UnixNanos midnight) =>
        _lastBar.TryGetValue(candles.MarketKey, out Bar bar) && bar.EventTime == midnight;

    private void Open(CarryPair pair, decimal notional)
    {
        Instrument spot = Instrument(pair.Spot);
        Instrument perpetual = Instrument(pair.Perpetual);
        decimal contracts = perpetual.MakeQuantity(notional / _lastBar[perpetual.Id].Close.Value).Value;
        Quantity coins = spot.MakeQuantity(contracts * pair.CoinsPerContract);
        if (contracts > 0m && coins.Value == contracts * pair.CoinsPerContract)
        {
            SubmitOrder(OrderFactory.Market(spot.Id, OrderSide.Buy, coins));
            SubmitOrder(OrderFactory.Market(perpetual.Id, OrderSide.Sell, perpetual.MakeQuantity(contracts)));
        }
    }

    private void Close(CarryPair pair)
    {
        CloseAllPositions(pair.Spot.MarketKey);
        CloseAllPositions(pair.Perpetual.MarketKey);
    }

    private Instrument Instrument(CandleSeries candles) =>
        Cache.Instrument(candles.MarketKey) ?? throw new InvalidOperationException($"No instrument for {candles.MarketKey}.");

    private decimal Equity()
    {
        Venue venue = Config.Pairs[0].Spot.MarketKey.Venue;
        decimal balance = Portfolio.Account(venue)?.BalanceTotal(Currencies.USDT)?.Amount
            ?? throw new InvalidOperationException($"No USDT account at {venue}.");
        return balance + (Portfolio.UnrealizedPnls(venue).TryGetValue(Currencies.USDT, out Money open) ? open.Amount : 0m);
    }
}
