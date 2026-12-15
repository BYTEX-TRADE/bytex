// SPDX-License-Identifier: Apache-2.0
using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;
using Bytex.Indicators;

namespace Slx202.BtcAltRsRotation;

/// <summary>Trades one spot asset while BTC sets the regime and the unit of relative strength.</summary>
public sealed class BtcAltRsRotation : Strategy<BtcAltRsRotationConfig>
{
    private readonly ExponentialMovingAverage _btcFast = new(50);
    private readonly ExponentialMovingAverage _btcMacro = new(100);
    private readonly AverageTrueRange _btcAtr = new(14);
    private readonly AverageTrueRange _altAtr = new(14);
    private readonly AverageDirectionalIndex _adx = new(14);
    private readonly ExponentialMovingAverage _altTrend;
    private readonly ExponentialMovingAverage _rsFast;
    private readonly ExponentialMovingAverage _rsSlow;
    private readonly RateOfChange _rsRoc;
    private Checkpoint _checkpoint = new();

    public BtcAltRsRotation(BtcAltRsRotationConfig config)
        : base(config)
    {
        config.Validate();
        _altTrend = new(config.AltTrendPeriod);
        _rsFast = new(config.RsFastPeriod);
        _rsSlow = new(config.RsSlowPeriod);
        _rsRoc = new(config.RsRocPeriod);
    }

    private Instrument Asset => Cache.Instrument(Config.Asset.MarketKey)
        ?? throw new InvalidOperationException("Missing traded instrument in the catalog.");

    protected override void OnStart()
    {
        SubscribeBars(Config.Benchmark);
        SubscribeBars(Config.Asset);
    }

    protected override void OnStop()
    {
        UnsubscribeBars(Config.Asset);
        UnsubscribeBars(Config.Benchmark);
    }

    protected override void OnBar(Bar bar)
    {
        bool benchmark = bar.CandleSeries == Config.Benchmark;
        long time = bar.EventTime.Value;
        if ((!benchmark && bar.CandleSeries != Config.Asset) || bar.IsRevision
            || time <= _checkpoint.LastTime || bar.Close.Value <= 0m)
        {
            return;
        }

        // The engine merges the two ordered streams. A later stamp supersedes an orphan.
        // Keep the first observation of each leg and never carry a price across timestamps.
        var prices = new Prices(bar.High.Value, bar.Low.Value, bar.Close.Value);
        if (_checkpoint.Pending is not { } first || first.Time < time)
        {
            _checkpoint.Pending = new PendingBar(time, benchmark, prices);
            return;
        }

        if (first.Time != time || first.Benchmark == benchmark)
        {
            return;
        }

        Pair pair = benchmark ? new(prices, first.Prices) : new(first.Prices, prices);
        _checkpoint.Pending = null;
        _checkpoint.LastTime = time;
        _checkpoint.History.Add(pair);
        decimal rs = UpdateIndicators(pair);

        // A resting stop can have filled on this very bar before the strategy sees its close.
        if (time <= _checkpoint.ExitTime)
        {
            return;
        }

        if (_checkpoint.Cooldown > 0)
        {
            _checkpoint.Cooldown--;
            return;
        }

        if (!_btcMacro.IsInitialized || !_altTrend.IsInitialized || !_adx.IsInitialized
            || !_rsSlow.IsInitialized || !_rsRoc.IsInitialized)
        {
            return;
        }

        bool riskOn = _btcFast.Value > _btcMacro.Value && pair.Btc.Close > _btcMacro.Value
            && _btcAtr.Value / pair.Btc.Close < Config.PanicAtrFraction;

        var market = Config.Asset.MarketKey;
        if (Cache.OrdersInflight(marketKey: market, strategyId: StrategyId).Count != 0)
        {
            return;
        }

        Position? position = Cache.PositionsOpen(marketKey: market, strategyId: StrategyId).SingleOrDefault();
        if (position is not null)
        {
            ManageLong(position, pair.Alt, !riskOn || rs < _rsSlow.Value);
        }
        else if (riskOn && pair.Alt.Close > _altTrend.Value && _adx.Value >= Config.MinAdx
            && rs > _rsSlow.Value && _rsFast.Value > _rsSlow.Value && _rsRoc.Value > Config.MinRsRoc
            && Cache.OrdersOpenCount(marketKey: market, strategyId: StrategyId) == 0)
        {
            Enter(pair.Alt.Close);
        }
    }

    private decimal UpdateIndicators(Pair pair)
    {
        (Prices btc, Prices alt) = pair;
        _btcFast.UpdateRaw(btc.Close);
        _btcMacro.UpdateRaw(btc.Close);
        _btcAtr.Update(btc.High, btc.Low, btc.Close);
        _altTrend.UpdateRaw(alt.Close);
        _altAtr.Update(alt.High, alt.Low, alt.Close);
        _adx.Update(alt.High, alt.Low, alt.Close);
        decimal rs = alt.Close / btc.Close;
        _rsFast.UpdateRaw(rs);
        _rsSlow.UpdateRaw(rs);
        _rsRoc.UpdateRaw(rs);
        return rs;
    }

    private void Enter(decimal close)
    {
        Instrument asset = Asset;
        decimal free = Cache.AccountForVenue(asset.Id.Venue)?.BalanceFree(asset.QuoteCurrency)?.Amount ?? 0m;
        decimal distance = Config.InitialStopAtr * _altAtr.Value;
        if (free <= 0m || distance < asset.PriceIncrement.Value || distance >= close)
        {
            return;
        }

        decimal riskSize = free * Config.RiskFraction / distance;
        decimal cashSize = free * Config.MaxAllocation / (close * (1m + asset.TakerFee));
        decimal size = Math.Min(riskSize, cashSize);
        if (asset.MaxNotional is { } ceiling)
        {
            size = Math.Min(size, ceiling.Amount / close);
        }

        Quantity quantity = asset.MakeQuantity(Math.Min(size, asset.MaxQuantity?.Value ?? size), roundDown: true);
        if (quantity.IsZero || quantity.Value < (asset.MinQuantity?.Value ?? 0m)
            || quantity.Value * close < (asset.MinNotional?.Amount ?? 0m))
        {
            return;
        }

        // A zero-latency fill may call OnPositionOpened before SubmitOrder returns.
        _checkpoint.InitialRisk = distance;
        SubmitOrder(OrderFactory.Market(asset.Id, OrderSide.Buy, quantity, TimeInForce.Ioc));
    }

    protected override void OnPositionOpened(PositionOpened e)
    {
        if (e.MarketKey == Config.Asset.MarketKey)
        {
            // Do not credit a high that preceded the entry fill.
            _checkpoint.Peak = e.AvgPxOpen;
            _checkpoint.Stop = e.AvgPxOpen - _checkpoint.InitialRisk;
            PlaceStop(e.Quantity, e.PositionId);
        }
    }

    private Price StopPrice()
    {
        decimal tick = Asset.PriceIncrement.Value;
        return Asset.MakePrice(Math.Ceiling(_checkpoint.Stop / tick) * tick);
    }

    private void PlaceStop(Quantity quantity, PositionId positionId)
    {
        SubmitOrder(OrderFactory.StopMarket(Config.Asset.MarketKey, OrderSide.Sell, quantity, StopPrice(),
            reduceOnly: true), positionId);
    }

    private void ManageLong(Position position, Prices alt, bool exit)
    {
        IReadOnlyList<Order> orders = Cache.OrdersOpen(marketKey: position.MarketKey, strategyId: StrategyId);
        if (orders.Any(o => o.IsPending || o.Type == OrderType.Market))
        {
            return;
        }

        Order? stop = orders.SingleOrDefault(o => o.Type == OrderType.StopMarket);
        _checkpoint.Peak = Math.Max(_checkpoint.Peak, alt.High);
        bool tighten = _checkpoint.Peak >= position.AvgPxOpen + 1.5m * _checkpoint.InitialRisk;
        decimal trail = (tighten ? Config.TightTrailAtr : Config.TrailAtr) * _altAtr.Value;
        _checkpoint.Stop = Math.Max(_checkpoint.Stop, _checkpoint.Peak - trail);

        // A newly calculated trigger can already be above the close. Exit at market in
        // that case. Applying it to the completed bar's low would use future information.
        Price trigger = StopPrice();
        if (exit || alt.Close <= trigger.Value)
        {
            if (stop is not null)
            {
                CancelOrder(stop);
            }

            ClosePosition(position, timeInForce: TimeInForce.Ioc);
        }
        else if (stop is null)
        {
            PlaceStop(position.Quantity, position.Id);
        }
        else if (trigger.Value > stop.TriggerPrice?.Value || stop.LeavesQuantity != position.Quantity)
        {
            // The venue expects the total order size, including any fills already received.
            Quantity total = Asset.MakeQuantity(stop.FilledQuantity.Value + position.Quantity.Value);
            ModifyOrder(stop, quantity: total, triggerPrice: trigger);
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.MarketKey == Config.Asset.MarketKey)
        {
            _checkpoint.ExitTime = e.EventTime.Value;
            _checkpoint.Cooldown = e.RealizedPnl.Amount < 0m ? Config.CooldownBars : 0;
            _checkpoint.InitialRisk = _checkpoint.Peak = _checkpoint.Stop = 0m;
        }
    }

    private readonly record struct Prices(decimal High, decimal Low, decimal Close);

    private readonly record struct PendingBar(long Time, bool Benchmark, Prices Prices);

    private readonly record struct Pair(Prices Btc, Prices Alt);

    private sealed class Checkpoint
    {
        public long LastTime { get; set; }

        public PendingBar? Pending { get; set; }

        public long ExitTime { get; set; }

        public int Cooldown { get; set; }

        public decimal InitialRisk { get; set; }

        public decimal Peak { get; set; }

        public decimal Stop { get; set; }

        public List<Pair> History { get; init; } = [];
    }

    // JSON writes decimal numbers invariantly. Keep all HLC inputs because Wilder smoothing
    // and EMA seeds cannot be reconstructed exactly from a fixed lookback window.
    protected override IDictionary<string, byte[]> OnSave() => new Dictionary<string, byte[]>(StringComparer.Ordinal)
    {
        ["config"] = JsonSerializer.SerializeToUtf8Bytes(Config, BytexJson.Options),
        ["rotation-v1"] = JsonSerializer.SerializeToUtf8Bytes(_checkpoint),
    };

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (!state.TryGetValue("rotation-v1", out byte[]? data) || !state.TryGetValue("config", out byte[]? config)
            || !config.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(Config, BytexJson.Options)))
        {
            throw new InvalidOperationException("Incompatible rotation checkpoint or strategy configuration.");
        }

        Checkpoint restored = JsonSerializer.Deserialize<Checkpoint>(data) ?? throw new JsonException();
        if (restored.Pending is { } pending && pending.Time <= restored.LastTime)
        {
            throw new JsonException(string.Create(CultureInfo.InvariantCulture,
                $"Pending close {pending.Time} precedes or repeats a processed close."));
        }

        ResetIndicators();
        _checkpoint = restored;
        foreach (Pair pair in restored.History)
        {
            UpdateIndicators(pair);
        }
    }

    protected override void OnReset()
    {
        base.OnReset();
        ResetIndicators();
        _checkpoint = new();
    }

    private void ResetIndicators()
    {
        _btcFast.Reset();
        _btcMacro.Reset();
        _btcAtr.Reset();
        _altTrend.Reset();
        _altAtr.Reset();
        _adx.Reset();
        _rsFast.Reset();
        _rsSlow.Reset();
        _rsRoc.Reset();
    }
}
