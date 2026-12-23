// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;
using Bytex.Indicators;

namespace Slx202;

/// <summary>Bid for a retest of a breakout and let the simulated venue manage the two exits.</summary>
public sealed class OkxPostOnlyOco : Strategy<OkxPostOnlyOcoConfig>
{
    private readonly ExponentialMovingAverage _fast = new(20);
    private readonly ExponentialMovingAverage _slow = new(50);
    private readonly ExponentialMovingAverage _trend = new(100);
    private readonly AverageDirectionalIndex _adx = new(14);
    private readonly AverageTrueRange _atr = new(14);
    private readonly DonchianChannel _channel = new(20, excludeCurrent: true);
    private Checkpoint _state = new();

    public OkxPostOnlyOco(OkxPostOnlyOcoConfig config)
        : base(config)
    {
        config.Validate();
    }

    protected override void OnStart() => SubscribeBars(Config.Series);

    protected override void OnStop() => UnsubscribeBars(Config.Series);

    protected override void OnBar(Bar bar)
    {
        long time = bar.EventTime.Value;
        decimal close = bar.Close.Value;
        if (bar.CandleSeries != Config.Series || bar.IsRevision || time <= _state.LastTime || close <= 0m)
        {
            return;
        }

        var sample = new Sample(bar.High.Value, bar.Low.Value, close);
        _state.LastTime = time;
        _state.History.Add(sample);
        UpdateIndicators(sample);

        var market = Config.Series.MarketKey;
        if (!_trend.IsInitialized || !_adx.IsInitialized || time <= _state.ExitTime
            || Cache.PositionsOpenCount(marketKey: market, strategyId: StrategyId) > 0
            || Cache.OrdersInflight(marketKey: market, strategyId: StrategyId).Count > 0)
        {
            return;
        }

        bool uptrend = close > _trend.Value && _fast.Value > _slow.Value && _adx.Value >= Config.MinAdx
            && _atr.Value > 0m && _atr.Value < Config.MaxAtrFraction * close;
        IReadOnlyList<Order> open = Cache.OrdersOpen(marketKey: market, strategyId: StrategyId);
        if (open.Count > 0)
        {
            // Matching has already used this bar. Cancel only the unfilled OTO parent.
            Order? bid = open.SingleOrDefault(o => o.IsBuy && o.Contingency == ContingencyType.Oto);
            if (bid is not null && !bid.IsPending && bid.FilledQuantity.IsZero
                && (!uptrend || _state.History.Count - _state.BidBar >= Config.EntryTtlBars))
            {
                CancelOrder(bid);
            }

            return;
        }

        if (uptrend && close > _channel.Upper)
        {
            PlaceBracket(close);
        }
    }

    private void UpdateIndicators(Sample sample)
    {
        _fast.UpdateRaw(sample.Close);
        _slow.UpdateRaw(sample.Close);
        _trend.UpdateRaw(sample.Close);
        _atr.Update(sample.High, sample.Low, sample.Close);
        _adx.Update(sample.High, sample.Low, sample.Close);
        _channel.Update(sample.High, sample.Low);
    }

    private void PlaceBracket(decimal close)
    {
        Instrument asset = Cache.Instrument(Config.Series.MarketKey)
            ?? throw new InvalidOperationException("The OKX instrument is missing from the catalog.");
        decimal tick = asset.PriceIncrement.Value;
        decimal dip = Math.Max(tick, Config.PullbackAtr * _atr.Value);
        decimal bid = Math.Floor(Math.Min(_channel.Upper, close - dip) / tick) * tick;
        decimal stop = Math.Floor((bid - Config.StopAtr * _atr.Value) / tick) * tick;
        decimal target = Math.Ceiling((bid + Config.TargetAtr * _atr.Value) / tick) * tick;
        if (stop <= 0m || stop >= bid || target <= bid || close - bid < dip)
        {
            return;
        }

        decimal free = Cache.AccountForVenue(asset.Id.Venue)?.BalanceFree(asset.QuoteCurrency)?.Amount ?? 0m;
        if (free <= 0m)
        {
            return;
        }

        // The cash venue checks affordability at the taker rate even for a post-only bid.
        decimal reserve = Math.Max(asset.MakerFee, asset.TakerFee);
        decimal riskSize = free * Config.RiskFraction / (bid - stop);
        decimal cashSize = free * Config.MaxAllocation / (bid * (1m + reserve));
        decimal size = Math.Min(riskSize, cashSize);
        if (asset.MaxNotional is { } cap)
        {
            size = Math.Min(size, cap.Amount / target);
        }

        Quantity quantity = asset.MakeQuantity(Math.Min(size, asset.MaxQuantity?.Value ?? size), roundDown: true);
        if (quantity.IsZero || quantity.Value < (asset.MinQuantity?.Value ?? 0m)
            || quantity.Value * stop < (asset.MinNotional?.Amount ?? 0m))
        {
            return;
        }

        OrderList bracket = OrderFactory.BracketOrder(asset.Id, OrderSide.Buy, quantity,
            stopLossTrigger: asset.MakePrice(stop), takeProfitPrice: asset.MakePrice(target),
            entryPrice: asset.MakePrice(bid), entryType: OrderType.Limit,
            stopLossType: OrderType.StopMarket, takeProfitType: OrderType.Limit,
            entryPostOnly: true, takeProfitPostOnly: true);

        // An OHLC move can cross both bid and stop in one step. Release the passive
        // target first so an immediately triggered stop can cancel its working sibling.
        // Keep the factory's list ID, orders, parent IDs and reciprocal OUO links.
        Order takeProfit = bracket.Orders.Single(o => o.IsSell && o.Type == OrderType.Limit);
        Order stopLoss = bracket.Orders.Single(o => o.Type == OrderType.StopMarket);
        _state.BidBar = _state.History.Count;
        SubmitOrderList(new OrderList(bracket.Id, [bracket.First, takeProfit, stopLoss]));
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.MarketKey == Config.Series.MarketKey)
        {
            _state.ExitTime = e.EventTime.Value;
        }
    }

    private readonly record struct Sample(decimal High, decimal Low, decimal Close);

    private sealed class Checkpoint
    {
        public long LastTime { get; set; }

        public long ExitTime { get; set; }

        public int BidBar { get; set; }

        public List<Sample> History { get; init; } = [];
    }

    protected override IDictionary<string, byte[]> OnSave() => new Dictionary<string, byte[]>(StringComparer.Ordinal)
    {
        ["config"] = JsonSerializer.SerializeToUtf8Bytes(Config, BytexJson.Options),
        ["pullback-v1"] = JsonSerializer.SerializeToUtf8Bytes(_state),
    };

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (!state.TryGetValue("pullback-v1", out byte[]? data) || !state.TryGetValue("config", out byte[]? config)
            || !config.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(Config, BytexJson.Options)))
        {
            throw new InvalidOperationException("Checkpoint version or strategy settings do not match.");
        }

        Checkpoint restored = JsonSerializer.Deserialize<Checkpoint>(data) ?? throw new JsonException();
        if (restored.BidBar < 0 || restored.BidBar > restored.History.Count)
        {
            throw new JsonException("Invalid submission bar in checkpoint.");
        }

        // Replay only indicator inputs. Truncating EMA or Wilder history changes later prices.
        ResetIndicators();
        _state = restored;
        foreach (Sample sample in restored.History)
        {
            UpdateIndicators(sample);
        }
    }

    protected override void OnReset()
    {
        base.OnReset();
        ResetIndicators();
        _state = new();
    }

    private void ResetIndicators()
    {
        _fast.Reset();
        _slow.Reset();
        _trend.Reset();
        _atr.Reset();
        _adx.Reset();
        _channel.Reset();
    }
}
