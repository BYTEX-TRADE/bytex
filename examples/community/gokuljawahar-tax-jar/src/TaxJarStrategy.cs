using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace TaxJar;

public sealed record TaxJarConfig : StrategyConfig
{
    /// <summary>One candle series per coin. All coins share one jar, because one person pays one tax bill.</summary>
    public required IReadOnlyList<CandleSeries> CandleSeries { get; init; }

    public int EmaPeriod { get; init; } = 200;

    /// <summary>True reads the trend once a day, at the candle that closes at 00:00 UTC.</summary>
    public bool DailyTrend { get; init; }

    /// <summary>Buy at the first chance and never sell on the trend. This is the "just hold" comparison.</summary>
    public bool HoldOnly { get; init; }

    /// <summary>Keep the tax out of trading money, and stop buying when it exceeds the year's profit.</summary>
    public bool UseJar { get; init; } = true;

    /// <summary>Stop buying after any losing start to the year too, even when no tax is owed yet.</summary>
    public bool StopWhenNoTaxOwed { get; init; }

    /// <summary>For the control test: pause buying in exactly these windows instead of when the jar says so.</summary>
    public IReadOnlyList<PauseWindow>? FixedPauses { get; init; }

    /// <summary>For the control test: also sell when a fixed pause begins.</summary>
    public bool SellWhenPaused { get; init; }

    public TaxRules Tax { get; init; } = new();

    /// <summary>True taxes the plain price difference. False lets trading fees reduce the gain.</summary>
    public bool IgnoreFeesInGain { get; init; }

    /// <summary>The most of the account that may go into one coin.</summary>
    public decimal MaxCoinShare { get; init; } = 0.25m;

    /// <summary>Candles before this only warm up the average.</summary>
    public DateTimeOffset? TradeFrom { get; init; }

    /// <summary>Sell everything at the first candle that closes at or after this, and stop.</summary>
    public DateTimeOffset? SellEverythingAt { get; init; }
}

/// <summary>Buying is off from <paramref name="From"/> up to, but not including, <paramref name="To"/>.</summary>
public sealed record PauseWindow(DateTimeOffset From, DateTimeOffset To);

/// <summary>
/// Buys a coin while it trades above its moving average. The tax on each winning sale goes into a jar that is never
/// traded, and buying stops until the next tax year once the jar is bigger than the year's profit.
/// </summary>
public sealed class TaxJarStrategy : Strategy<TaxJarConfig>
{
    private const string LedgerKey = "tax-ledger";
    private const string AveragesKey = "averages";

    private readonly TaxLedger _ledger;
    private readonly Dictionary<CandleSeries, ExponentialMovingAverage> _averages;

    public TaxJarStrategy(TaxJarConfig config)
        : base(config)
    {
        if (config.CandleSeries.Count == 0)
        {
            throw new ArgumentException("Name at least one candle series.", nameof(config));
        }

        _ledger = new TaxLedger(config.Tax);
        _averages = config.CandleSeries.ToDictionary(s => s, _ => new ExponentialMovingAverage(config.EmaPeriod));
    }

    public TaxLedger Ledger => _ledger;

    /// <summary>Buying is off until the next tax year.</summary>
    public bool StoppedForTheYear => Config.UseJar
        && (_ledger.TaxExceedsProfit || (Config.StopWhenNoTaxOwed && _ledger.YearProfit < _ledger.Jar));

    protected override void OnStart()
    {
        foreach (CandleSeries series in Config.CandleSeries)
        {
            if (Cache.Instrument(series.MarketKey) is null)
            {
                Log.LogError("Instrument {MarketKey} not found, so it will not be traded.", series.MarketKey);
                continue;
            }

            SubscribeBars(series);
        }
    }

    protected override void OnBar(Bar bar)
    {
        DateTimeOffset now = bar.EventTime.ToDateTimeOffset();
        bool closing = Config.SellEverythingAt is { } end && now >= end;
        bool readsTrend = !Config.DailyTrend || now.TimeOfDay == TimeSpan.Zero;
        ExponentialMovingAverage average = _averages[bar.CandleSeries];
        if (readsTrend)
        {
            average.UpdateRaw(bar.Close.Value);
        }

        if (Config.TradeFrom is { } from && now < from)
        {
            return;
        }

        _ledger.AdvanceTo(now);
        MarketKey market = bar.CandleSeries.MarketKey;
        if (Cache.OrdersOpen(marketKey: market, strategyId: StrategyId).Count > 0
            || Cache.OrdersInflight(marketKey: market, strategyId: StrategyId).Count > 0)
        {
            return;
        }

        if (closing)
        {
            CloseAllPositions(market);
            return;
        }

        if (Config.HoldOnly)
        {
            if (Portfolio.IsFlat(market))
            {
                Buy(bar);
            }

            return;
        }

        if (Config.SellWhenPaused && IsPaused(now))
        {
            CloseAllPositions(market);
            return;
        }

        if (!readsTrend || !average.IsInitialized)
        {
            return;
        }

        if (bar.Close.Value < average.Value)
        {
            CloseAllPositions(market);
        }
        else if (bar.Close.Value > average.Value && Portfolio.IsFlat(market) && !IsPaused(now))
        {
            Buy(bar);
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        decimal gain = e.RealizedPnl.Amount;
        if (Config.IgnoreFeesInGain && Cache.Position(e.PositionId) is { AvgPxClose: { } sold } position)
        {
            gain = (sold - position.AvgPxOpen) * position.BuyQuantity.Value;
        }

        _ledger.RecordSale(e.EventTime.ToDateTimeOffset(), gain);
    }

    protected override IDictionary<string, byte[]> OnSave() => new Dictionary<string, byte[]>(StringComparer.Ordinal)
    {
        [LedgerKey] = _ledger.Save(),
        [AveragesKey] = JsonSerializer.SerializeToUtf8Bytes(
            _averages.ToDictionary(a => a.Key.ToString(), a => new SavedAverage(a.Value.Value, a.Value.Count))),
    };

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (state.TryGetValue(LedgerKey, out byte[]? ledger))
        {
            _ledger.Load(ledger);
        }

        if (!state.TryGetValue(AveragesKey, out byte[]? bytes)
            || JsonSerializer.Deserialize<Dictionary<string, SavedAverage>>(bytes) is not { } saved)
        {
            return;
        }

        foreach ((CandleSeries series, ExponentialMovingAverage average) in _averages)
        {
            if (saved.TryGetValue(series.ToString(), out SavedAverage? was))
            {
                // Feeding an average its own value leaves the value unchanged and only counts the candle.
                average.Reset();
                for (int i = 0; i < Math.Min(was.Count, Config.EmaPeriod); i++)
                {
                    average.UpdateRaw(was.Value);
                }
            }
        }
    }

    private bool IsPaused(DateTimeOffset now) => Config.FixedPauses is { } windows
        ? windows.Any(w => now >= w.From && now < w.To)
        : StoppedForTheYear;

    private void Buy(Bar bar)
    {
        MarketKey market = bar.CandleSeries.MarketKey;
        if (Cache.Instrument(market) is not { } instrument
            || Portfolio.Account(market.Venue) is not { } account
            || account.BalanceFree(instrument.QuoteCurrency) is not { } free)
        {
            return;
        }

        // The simulator and most exchanges leave paid tax in the balance; it is no longer the trader's to use.
        decimal notMine = _ledger.PaidOut + (Config.UseJar ? _ledger.Jar : 0m);
        decimal cash = free.Amount - notMine;
        decimal wealth = cash + OpenValue(market.Venue);
        decimal spend = Math.Min(cash, wealth * Config.MaxCoinShare);
        if (spend <= 0m)
        {
            return;
        }

        // A buy on a candle is filled part-way from the close to the high, so leave room for that, a tick and the fee.
        decimal price = bar.Close.Value + ((bar.High.Value - bar.Close.Value) / 2m) + (2m * instrument.PriceIncrement.Value);
        Quantity quantity = instrument.MakeQuantity(spend / (price * (1m + instrument.TakerFee)));
        if (quantity.Value > 0m)
        {
            SubmitOrder(OrderFactory.Market(market, OrderSide.Buy, quantity));
        }
    }

    private decimal OpenValue(Venue venue) => Cache.PositionsOpen(venue: venue, strategyId: StrategyId)
        .Sum(p => p.Quantity.Value * (Config.CandleSeries.Where(s => s.MarketKey == p.MarketKey)
            .Select(s => Cache.Bar(s)?.Close.Value).FirstOrDefault() ?? p.AvgPxOpen));

    private sealed record SavedAverage(decimal Value, int Count);
}
