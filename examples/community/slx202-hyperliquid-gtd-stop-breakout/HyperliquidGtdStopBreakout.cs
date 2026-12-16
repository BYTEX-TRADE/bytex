// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;

namespace Slx202;

/// <summary>Rest one expiring breakout stop outside a contracting four-hour range.</summary>
public sealed class HyperliquidGtdStopBreakout : Strategy<HyperliquidGtdStopBreakoutConfig>
{
    private const string SnapshotKey = "hl-breakout-v1";
    private const string RestoredTimer = "restored-entry";
    private const int FundingHours = 24;
    private Snapshot _state = new();

    public HyperliquidGtdStopBreakout(HyperliquidGtdStopBreakoutConfig config)
        : base(config)
    {
        config.Validate();
    }

    private Instrument Contract => Cache.Instrument(Config.Series.MarketKey)
        ?? throw new InvalidOperationException("Missing BTC perpetual.");

    private IReadOnlyList<Order> WorkingOrders() =>
        Cache.OrdersOpen(marketKey: Config.Series.MarketKey, strategyId: StrategyId);

    protected override void OnStart()
    {
        if (RunningIn != TradingEnvironment.Backtest)
        {
            throw new NotSupportedException("This example relies on the Bytex simulator's native trailing stops.");
        }

        if (Contract is not CryptoPerpetual { IsInverse: false, SettlementCurrency.Code: "USDC" }
            || Cache.AccountForVenue(Contract.Venue) is not MarginAccount)
        {
            throw new InvalidOperationException("Expected a linear USDC perpetual on a margin account.");
        }

        // SubmitOrder registers a private strategy timer. A replacement instance must
        // restore that deadline without submitting the cached order a second time.
        if (Cache.Orders(marketKey: Contract.Id, strategyId: StrategyId)
            .SingleOrDefault(o => !o.IsClosed && o.Type == OrderType.StopLimit) is { } entry)
        {
            if (entry.ExpireTime is not { } expiry || _state.Atr <= 0m || entry.CreatedTime.Value > _state.LastClose)
            {
                throw new InvalidOperationException("The resting entry needs its original deadline and risk state.");
            }

            if (expiry <= Clock.Timestamp)
            {
                CancelOrder(entry);
            }
            else
            {
                SetTimeAlert(RestoredTimer, expiry, _ =>
                {
                    if (entry.IsOpen && !entry.IsPending)
                    {
                        CancelOrder(entry);
                    }
                });
            }
        }

        SubscribeFundingRates(Config.Series.MarketKey);
        SubscribeBars(Config.Series);
    }

    protected override void OnStop()
    {
        UnsubscribeBars(Config.Series);
        UnsubscribeFundingRates(Config.Series.MarketKey);
        CancelTimer(RestoredTimer);
        foreach (Order order in Cache.Orders(marketKey: Config.Series.MarketKey, strategyId: StrategyId)
            .Where(o => o.Type == OrderType.StopLimit && !o.IsClosed))
        {
            CancelGtdExpiry(order);
        }
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        long hour = update.EventTime.Value / UnixNanos.NanosPerHour;
        if (update.MarketKey != Config.Series.MarketKey || hour <= _state.LastFundingHour)
        {
            return;
        }

        if (hour != _state.LastFundingHour + 1)
        {
            _state.Rates.Clear();
        }

        _state.LastFundingHour = hour;
        _state.Rates.Add(update.Rate);
        if (_state.Rates.Count > FundingHours)
        {
            _state.Rates.RemoveAt(0);
        }
    }

    protected override void OnBar(Bar bar)
    {
        long time = bar.EventTime.Value;
        if (bar.CandleSeries != Config.Series || bar.IsRevision || time <= _state.LastClose
            || bar.Low.Value <= 0m || bar.Low.Value > bar.Close.Value || bar.High.Value < bar.Close.Value)
        {
            return;
        }

        // A gap breaks the comparison. Existing orders still belong to the venue.
        if (time - _state.LastClose != Config.Series.Spec.IntervalNanos)
        {
            _state.Bars.Clear();
        }

        _state.LastClose = time;
        int n = Config.ChannelBars;
        var bars = _state.Bars;
        bars.Add(new Sample(bar.High.Value, bar.Low.Value, bar.Close.Value));
        if (bars.Count > 2 * n)
        {
            bars.RemoveAt(0);
        }

        var market = Config.Series.MarketKey;
        var expiry = bar.EventTime.AddNanos(Config.TtlBars * Config.Series.Spec.IntervalNanos);
        if (bars.Count < 2 * n || time <= _state.LastExit || expiry >= Config.SessionEnd
            || _state.Rates.Count != FundingHours || _state.LastFundingHour != time / UnixNanos.NanosPerHour - 1
            || Cache.PositionsOpenCount(marketKey: market, strategyId: StrategyId) != 0
            || WorkingOrders().Count != 0 || Cache.OrdersInflight(marketKey: market, strategyId: StrategyId).Count != 0)
        {
            return;
        }

        // Two disjoint Donchian windows. Require contraction on both sides.
        var previous = bars.Take(n);
        var current = bars.Skip(n);
        decimal upper = current.Max(b => b.High);
        decimal lower = current.Min(b => b.Low);
        decimal priorHigh = previous.Max(b => b.High);
        decimal priorLow = previous.Min(b => b.Low);
        decimal width = upper - lower;
        if (width <= 0m || lower <= priorLow || upper >= priorHigh
            || width > Config.CompressionRatio * (priorHigh - priorLow))
        {
            return;
        }

        decimal close = bar.Close.Value;
        // Do not chase the side that paid carry over the previous day.
        decimal carry = _state.Rates.Sum();
        bool buy = carry < 0m;
        if (carry == 0m || (buy ? close < upper - width / 4m : close > lower + width / 4m))
        {
            return;
        }

        decimal trueRange = 0m;
        for (int i = n; i < bars.Count; i++)
        {
            decimal last = bars[i - 1].Close;
            trueRange += Math.Max(last, bars[i].High) - Math.Min(last, bars[i].Low);
        }

        Arm(expiry, buy, buy ? upper : lower, trueRange / n);
    }

    private void Arm(UnixNanos expiry, bool buy, decimal edge, decimal atr)
    {
        Instrument asset = Contract;
        // Whole dollars satisfy BTC's significant-figure rule even above 100,000.
        decimal trigger = buy ? decimal.Floor(edge) + 1m : decimal.Ceiling(edge) - 1m;
        decimal buffer = decimal.Ceiling(atr * Config.LimitBufferAtr);
        decimal limit = buy ? trigger + buffer : trigger - buffer;
        decimal distance = decimal.Ceiling(atr * Config.InitialStopAtr);
        if (atr <= 0m || limit <= 0m || trigger <= distance)
        {
            return;
        }

        decimal free = Cache.AccountForVenue(asset.Venue)?.BalanceFree(asset.SettlementCurrency)?.Amount ?? 0m;
        if (free <= 0m)
        {
            return;
        }

        decimal reference = Math.Max(trigger, limit);
        decimal fees = Math.Max(asset.MakerFee, asset.TakerFee) * (2m * reference + distance);
        decimal size = Math.Min(free * Config.RiskFraction / (distance + fees),
            free * Config.MaxAllocation / reference);
        if (asset.MaxNotional is { } cap)
        {
            size = Math.Min(size, cap.Amount / reference);
        }

        Quantity quantity = asset.MakeQuantity(Math.Min(size, asset.MaxQuantity?.Value ?? size), roundDown: true);
        if (quantity.IsZero || quantity.Value < (asset.MinQuantity?.Value ?? 0m)
            || quantity.Value * Math.Min(trigger, limit) < Math.Max(10m, asset.MinNotional?.Amount ?? 0m))
        {
            return;
        }

        // Freeze volatility before submission. No part of the fill bar informs sizing.
        _state.Atr = atr;
        SubmitOrder(OrderFactory.StopLimit(asset.Id, buy ? OrderSide.Buy : OrderSide.Sell, quantity,
            asset.MakePrice(limit), asset.MakePrice(trigger), timeInForce: TimeInForce.Gtd, expireTime: expiry));
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.MarketKey != Config.Series.MarketKey || e.OrderType != OrderType.StopLimit)
        {
            return;
        }

        CancelTimer(RestoredTimer);
        if (Cache.Order(e.ClientOrderId) is { IsOpen: true, IsPending: false } remainder)
        {
            CancelOrder(remainder);
        }

        // Each fill gets its own protection. A non-null initial trigger is a hard
        // bound on the native trail, even when its offset exceeds the initial risk.
        decimal stop = decimal.Ceiling(_state.Atr * Config.InitialStopAtr);
        decimal trigger = e.IsBuy ? e.LastPx.Value - stop : e.LastPx.Value + stop;
        decimal offset = decimal.Ceiling(_state.Atr * Config.TrailAtr);
        SubmitOrder(OrderFactory.TrailingStopMarket(e.MarketKey, e.IsBuy ? OrderSide.Sell : OrderSide.Buy,
            e.LastQty, offset, triggerPrice: Contract.MakePrice(trigger), reduceOnly: true), e.PositionId);
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.MarketKey != Config.Series.MarketKey)
        {
            return;
        }

        _state.LastExit = e.EventTime.Value;
        foreach (Order order in WorkingOrders().Where(o => !o.IsPending))
        {
            CancelOrder(order);
        }
    }

    protected override void OnOrderEvent(OrderEvent e)
    {
        if (e is (OrderCanceled or OrderExpired or OrderRejected or OrderDenied)
            && Cache.Order(e.ClientOrderId)?.Type == OrderType.StopLimit)
        {
            CancelTimer(RestoredTimer);
        }

        // An expiry can beat its managed cancel to the venue. A refused
        // cancellation of a still-working order is a different failure.
        if (e is OrderRejected or OrderDenied
            || (e is OrderCancelRejected && Cache.Order(e.ClientOrderId)?.IsClosed != true))
        {
            throw new InvalidOperationException($"Order failed: {e.ClientOrderId} ({e.GetType().Name}).");
        }
    }

    private readonly record struct Sample(decimal High, decimal Low, decimal Close);

    private sealed class Snapshot
    {
        public long LastClose { get; set; }
        public long LastExit { get; set; }
        public long LastFundingHour { get; set; }
        public List<decimal> Rates { get; init; } = [];
        public decimal Atr { get; set; }
        public List<Sample> Bars { get; init; } = [];
    }

    protected override IDictionary<string, byte[]> OnSave() => new Dictionary<string, byte[]>(StringComparer.Ordinal)
    {
        ["config"] = JsonSerializer.SerializeToUtf8Bytes(Config, BytexJson.Options),
        [SnapshotKey] = JsonSerializer.SerializeToUtf8Bytes(_state),
    };

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (!state.TryGetValue(SnapshotKey, out var bytes) || !state.TryGetValue("config", out var config)
            || !config.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(Config, BytexJson.Options)))
        {
            throw new InvalidOperationException("Incompatible checkpoint version or strategy configuration.");
        }

        var saved = JsonSerializer.Deserialize<Snapshot>(bytes) ?? throw new JsonException();
        if (saved.LastClose < 0 || saved.LastExit < 0 || saved.Atr < 0m || saved.Bars is null
            || saved.LastFundingHour < 0 || saved.Rates is null || saved.Rates.Count > FundingHours
            || (saved.Rates.Count == 0) != (saved.LastFundingHour == 0)
            || saved.Bars.Count > 2 * Config.ChannelBars || (saved.Bars.Count == 0) != (saved.LastClose == 0)
            || saved.Bars.Any(b => b.Low <= 0m || b.Close < b.Low || b.Close > b.High))
        {
            throw new InvalidDataException("Invalid breakout checkpoint.");
        }

        _state = saved;
    }

    protected override void OnReset()
    {
        base.OnReset();
        _state = new();
    }
}
