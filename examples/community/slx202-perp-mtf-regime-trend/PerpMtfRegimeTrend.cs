// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;
using Bytex.Indicators;

namespace Slx202.PerpMtf;

/// <summary>
/// Take the first eligible hourly breakout of each uninterrupted four-hour trend.
/// All triggers are close-confirmed. An exchange stop resting across the two overlapping
/// series could match against a four-hour extreme from before the position existed.
/// </summary>
public sealed class PerpMtfRegimeTrend : Strategy<PerpMtfRegimeTrendConfig>
{
    private const string SnapshotKey = "perp-mtf-v1";
    private static readonly CandleSeries _macro = CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/4/last/provider");
    private static readonly CandleSeries _hourly = CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/1/last/provider");

    private readonly ExponentialMovingAverage _fast;
    private readonly ExponentialMovingAverage _slow;
    private readonly Supertrend _trend = new(10, 3m);
    private readonly AverageDirectionalIndex _adx = new(14);
    private readonly AverageTrueRange _atr = new(14);
    private readonly RelativeStrengthIndex _rsi = new(14);
    private readonly DonchianChannel _channel;
    private Snapshot _state = new();

    public PerpMtfRegimeTrend(PerpMtfRegimeTrendConfig config)
        : base(config)
    {
        config.Validate();
        _fast = new ExponentialMovingAverage(config.FastEma);
        _slow = new ExponentialMovingAverage(config.SlowEma);
        _channel = new DonchianChannel(config.BreakoutHours, excludeCurrent: true);
    }

    protected override void OnStart()
    {
        if (Cache.Instrument(_hourly.MarketKey) is not CryptoPerpetual { IsInverse: false } ||
            Cache.AccountForVenue(_hourly.MarketKey.Venue) is not MarginAccount)
        {
            throw new InvalidOperationException("ETHUSDT-PERP requires a linear perpetual instrument and a margin account.");
        }

        SubscribeBars(_macro);
        SubscribeBars(_hourly);
    }

    protected override void OnStop()
    {
        UnsubscribeBars(_hourly);
        UnsubscribeBars(_macro);
    }

    protected override void OnBar(Bar bar)
    {
        long time = bar.EventTime.Value;
        if (bar.CandleSeries == _macro && time > _state.LastMacro)
        {
            _state.LastMacro = time;
            _state.Macro.Add(new Sample(bar.High, bar.Low, bar.Close));
            UpdateMacro(bar);

            PositionSide next = Regime();
            if (next != _state.Regime)
            {
                _state.Regime = next;
                _state.Entered = false;
            }

            if (OpenPosition() is { } position && Opposes(position) && !OrderPending())
            {
                Exit(position, "FLIP");
            }

            return;
        }

        if (bar.CandleSeries != _hourly || time <= _state.LastHour)
        {
            return;
        }

        _state.LastHour = time;
        _state.Hourly.Add(new Sample(bar.High, bar.Low, bar.Close));
        UpdateHourly(bar);
        if (OrderPending())
        {
            return;
        }

        if (OpenPosition() is { } open)
        {
            Manage(open, bar);
        }
        else
        {
            TryEnter(bar);
        }
    }

    private void UpdateMacro(Bar bar)
    {
        _fast.Update(bar);
        _slow.Update(bar);
        _trend.Update(bar);
        _adx.Update(bar);
    }

    private void UpdateHourly(Bar bar)
    {
        _atr.Update(bar);
        _rsi.Update(bar);
        _channel.Update(bar);
    }

    private PositionSide Regime()
    {
        if (!_slow.IsInitialized || !_trend.IsInitialized || !_adx.IsInitialized || _adx.Value < Config.MinAdx)
        {
            return PositionSide.Flat;
        }

        if (_fast.Value > _slow.Value && _trend.Direction > 0 && _adx.PlusDi > _adx.MinusDi)
        {
            return PositionSide.Long;
        }

        if (_fast.Value < _slow.Value && _trend.Direction < 0 && _adx.MinusDi > _adx.PlusDi)
        {
            return PositionSide.Short;
        }

        return PositionSide.Flat;
    }

    private Position? OpenPosition() =>
        Cache.PositionsOpen(marketKey: _hourly.MarketKey, strategyId: StrategyId).SingleOrDefault();

    private bool OrderPending() =>
        Cache.OrdersOpenCount(marketKey: _hourly.MarketKey, strategyId: StrategyId) != 0 ||
        Cache.OrdersInflight(marketKey: _hourly.MarketKey, strategyId: StrategyId).Count != 0;

    private bool Opposes(Position position) =>
        _state.Regime != PositionSide.Flat && _state.Regime != position.Side;

    private void TryEnter(Bar bar)
    {
        // At a common close the config dispatches 4h first. Never use stale or future context
        // if a stream is delayed, absent, or delivered out of order after a restart.
        long time = bar.EventTime.Value;
        long expectedMacro = time - time % (4 * UnixNanos.NanosPerHour);
        if (_state.LastMacro != expectedMacro || _state.Entered || time <= _state.BlockThrough ||
            !_channel.IsInitialized || !_rsi.IsInitialized || !_atr.IsInitialized || _atr.Value <= 0m)
        {
            return;
        }

        decimal close = bar.Close.Value;
        bool breakout = _state.Regime switch
        {
            PositionSide.Long => close > _channel.Upper && _rsi.Value < Config.RsiCeiling,
            PositionSide.Short => close < _channel.Lower && _rsi.Value > 100m - Config.RsiCeiling,
            _ => false,
        };
        if (!breakout || close <= 0m)
        {
            return;
        }

        Instrument instrument = Cache.Instrument(_hourly.MarketKey)!;
        decimal free = Cache.AccountForVenue(instrument.Venue)?.BalanceFree(instrument.SettlementCurrency)?.Amount ?? 0m;
        decimal distance = Config.InitialStopAtr * _atr.Value;
        decimal multiplier = instrument.Multiplier.Value;
        decimal riskSize = free * Config.RiskFraction / (distance * multiplier);
        decimal capSize = free * Config.MaxNotionalLeverage / (close * multiplier);
        decimal limit = Math.Min(capSize, instrument.MaxQuantity?.Value ?? decimal.MaxValue);
        Quantity size = instrument.MakeQuantity(Math.Min(riskSize, limit));
        if (!Tradable(instrument, size.Value, close))
        {
            return;
        }

        // Fills can be synchronous. Save the distance before sending, then anchor R to the fill.
        _state.Risk = distance;
        SubmitOrder(OrderFactory.Market(instrument.Id, _state.Regime.ToOrderSide(), size, TimeInForce.Ioc, tags: ["BREAKOUT"]));
    }

    private static bool Tradable(Instrument instrument, decimal size, decimal price) =>
        size >= (instrument.MinQuantity?.Value ?? instrument.SizeIncrement.Value) &&
        size * instrument.Multiplier.Value * price >= (instrument.MinNotional?.Amount ?? 0m);

    protected override void OnPositionOpened(PositionOpened e)
    {
        _state.Entered = true;
        _state.Scaled = false;
        _state.ExitReason = null;
        _state.High = _state.Low = e.AvgPxOpen;
        _state.Stop = e.Side == PositionSide.Long ? e.AvgPxOpen - _state.Risk : e.AvgPxOpen + _state.Risk;
    }

    private void Exit(Position position, string reason)
    {
        // If an IOC close gets only a partial fill, keep trying to flatten on subsequent closes.
        _state.ExitReason = reason;
        ClosePosition(position, tags: [reason], timeInForce: TimeInForce.Ioc);
    }

    private void Manage(Position position, Bar bar)
    {
        if (_state.ExitReason is { } reason)
        {
            Exit(position, reason);
            return;
        }

        if (_state.Risk <= 0m || Opposes(position))
        {
            // Refuse to run an unmanaged position if a node restored holdings without a checkpoint.
            Exit(position, _state.Risk <= 0m ? "NO_STATE" : "FLIP");
            return;
        }

        _state.High = Math.Max(_state.High, bar.High.Value);
        _state.Low = Math.Min(_state.Low, bar.Low.Value);
        if (_state.Scaled)
        {
            Tighten(position.IsLong, position.AvgPxOpen);
        }

        decimal close = bar.Close.Value;
        if (position.IsLong ? close <= _state.Stop : close >= _state.Stop)
        {
            Exit(position, _state.Scaled ? "TRAIL" : "STOP");
            return;
        }

        decimal gain = position.IsLong ? close - position.AvgPxOpen : position.AvgPxOpen - close;
        if (_state.Scaled || gain < Config.TakeProfitR * _state.Risk)
        {
            return;
        }

        Instrument instrument = position.Instrument;
        Quantity trim = instrument.MakeQuantity(position.Quantity.Value * Config.ScaleOutFraction);
        if (!Tradable(instrument, trim.Value, close) || !Tradable(instrument, position.Quantity.Value - trim.Value, close))
        {
            Exit(position, "UNSPLITTABLE");
            return;
        }

        SubmitOrder(OrderFactory.Market(instrument.Id, position.Side.ClosingSide(), trim, TimeInForce.Ioc,
            reduceOnly: true, tags: ["SCALE"]), position.Id);
    }

    protected override void OnPositionChanged(PositionChanged e)
    {
        // A rejected order must never switch a full position into runner mode.
        if (_state.ExitReason is null && e.Quantity.Value < e.PeakQuantity.Value)
        {
            _state.Scaled = true;
            Tighten(e.Side == PositionSide.Long, e.AvgPxOpen);
        }
    }

    private void Tighten(bool isLong, decimal entry)
    {
        decimal gap = Config.TrailAtr * _atr.Value;
        _state.Stop = isLong
            ? Math.Max(_state.Stop, Math.Max(entry, _state.High - gap))
            : Math.Min(_state.Stop, Math.Min(entry, _state.Low + gap));
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        // Block the exit timestamp as well, so a 4h exit cannot reverse on the matching 1h bar.
        int hours = e.RealizedPnl.IsNegative ? Config.CooldownHours : 0;
        _state.BlockThrough = checked(e.EventTime.Value + hours * UnixNanos.NanosPerHour);
        _state.Risk = _state.Stop = _state.High = _state.Low = 0m;
        _state.Scaled = false;
        _state.ExitReason = null;
    }

    // The recursive indicators have no public checkpoint API. Replay only their exact inputs,
    // without invoking order logic. A truncated warm-up would change EMA and Wilder seeds.
    private readonly record struct Sample(Price High, Price Low, Price Close)
    {
        public Bar ToBar() => new() { High = High, Low = Low, Close = Close };
    }

    private sealed class Snapshot
    {
        public List<Sample> Macro { get; init; } = [];
        public List<Sample> Hourly { get; init; } = [];
        public long LastMacro { get; set; }
        public long LastHour { get; set; }
        public PositionSide Regime { get; set; }
        public bool Entered { get; set; }
        public decimal Risk { get; set; }
        public decimal Stop { get; set; }
        public decimal High { get; set; }
        public decimal Low { get; set; }
        public bool Scaled { get; set; }
        public string? ExitReason { get; set; }
        public long BlockThrough { get; set; }
    }

    // System.Text.Json writes invariant decimal numbers. Bytex's price converter preserves tick precision.
    protected override IDictionary<string, byte[]> OnSave() => new Dictionary<string, byte[]>(StringComparer.Ordinal)
    {
        [SnapshotKey] = JsonSerializer.SerializeToUtf8Bytes(_state, BytexJson.Options),
    };

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (!state.TryGetValue(SnapshotKey, out byte[]? data))
        {
            return;
        }

        _state = JsonSerializer.Deserialize<Snapshot>(data, BytexJson.Strict)
            ?? throw new JsonException("Missing perpetual strategy checkpoint.");
        ResetIndicators();
        foreach (Sample sample in _state.Macro)
        {
            UpdateMacro(sample.ToBar());
        }

        foreach (Sample sample in _state.Hourly)
        {
            UpdateHourly(sample.ToBar());
        }
    }

    private void ResetIndicators()
    {
        _fast.Reset();
        _slow.Reset();
        _trend.Reset();
        _adx.Reset();
        _atr.Reset();
        _rsi.Reset();
        _channel.Reset();
    }

    protected override void OnReset()
    {
        base.OnReset();
        ResetIndicators();
        _state = new Snapshot();
    }
}
