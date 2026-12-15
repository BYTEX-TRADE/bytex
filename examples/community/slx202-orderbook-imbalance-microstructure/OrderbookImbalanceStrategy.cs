// SPDX-License-Identifier: Apache-2.0
using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;
using Bytex.Indicators;

namespace Slx202.OrderbookImbalance;

public sealed class OrderbookImbalanceStrategy : Strategy<OrderbookImbalanceConfig>
{
    public const decimal BlockSize = 0.25m;
    private const decimal Bps = 10_000m;
    private const int Warmup = 300;
    private const string StateKey = "depth-continuation-v1";
    private readonly BookImbalance _imbalance;
    private Quantity _quantity;
    private int _lastUpdateCount;
    private Signals _signals = new();

    public OrderbookImbalanceStrategy(OrderbookImbalanceConfig config) : base(config)
    {
        config.Validate();
        _imbalance = new BookImbalance(config.Levels);
    }

    protected override void OnStart()
    {
        var marketKey = Config.MarketKey;
        var instrument = Cache.Instrument(marketKey) ?? throw new InvalidOperationException($"Missing {marketKey}.");
        _quantity = instrument.MakeQuantity(Config.Size);
        if (_quantity.Value != Config.Size || Config.Size % instrument.SizeIncrement.Value != 0m)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
                $"Size {Config.Size} must be a multiple of {instrument.SizeIncrement.Value}."));
        }

        RegisterIndicatorForOrderBook(marketKey, _imbalance);
        SubscribeOrderBook(marketKey, BookType.L2, depth: 0, interval: TimeSpan.FromDays(30));
        SubscribeTradeTicks(marketKey);
    }

    protected override void OnStop()
    {
        UnsubscribeTradeTicks(Config.MarketKey);
        UnsubscribeOrderBook(Config.MarketKey);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _imbalance.Reset();
        _lastUpdateCount = 0;
        _signals = new();
    }

    // The first event of a session can be either stream. Use the simulation clock
    // (receipt time) for both, including the exit deadline.
    private void BeginSession(UnixNanos now)
    {
        UnixNanos day = now.FloorTo(UnixNanos.NanosPerDay);
        if (day != _signals.Day)
        {
            _signals = new Signals { Day = day };
        }
    }

    protected override void OnTradeTick(TradeTick tick)
    {
        UnixNanos now = Clock.Timestamp;
        BeginSession(now);
        _signals.LastPrice = tick.Price.Value;
        _signals.LastPrint = now;

        if (tick.Size.Value < BlockSize || tick.Aggressor == AggressorSide.None)
        {
            return;
        }

        _signals.SignedVolume += tick.Aggressor == AggressorSide.Buyer ? tick.Size.Value : -tick.Size.Value;
        _signals.Volume += tick.Size.Value;
    }

    protected override void OnOrderBook(OrderBook book)
    {
        if (book.UpdateCount == _lastUpdateCount)
        {
            return;
        }

        _lastUpdateCount = book.UpdateCount;
        UnixNanos now = Clock.Timestamp;
        BeginSession(now);
        Signals s = _signals;
        UnixNanos flatten = s.Day.Add(Config.SessionEndUtc).Subtract(TimeSpan.FromSeconds(30));

        // Age the accumulators once per new snapshot, even in a quiet second.
        s.Volume *= 0.9m;
        s.SignedVolume *= 0.9m;
        bool complete = _imbalance.IsInitialized &&
            book.BidLevelCount >= Config.Levels && book.AskLevelCount >= Config.Levels;
        if (complete)
        {
            s.Depth += Config.BookAlpha * (_imbalance.Value - s.Depth);
            if (s.LastPrice > 0m)
            {
                s.Reference = s.Samples++ == 0 ? s.LastPrice : s.Reference + (s.LastPrice - s.Reference) / Warmup;
            }
        }

        if (Cache.OrdersInflight(marketKey: Config.MarketKey, strategyId: StrategyId).Count > 0 ||
            Cache.OrdersOpenCount(marketKey: Config.MarketKey, strategyId: StrategyId) > 0)
        {
            return;
        }

        Position? position = Cache.PositionsOpen(marketKey: Config.MarketKey, strategyId: StrategyId).SingleOrDefault();
        if (position is not null)
        {
            ManageExit(position, book, now, flatten);
            return;
        }

        if (now >= flatten.Subtract(TimeSpan.FromSeconds(30)) || now < s.ResumeAt ||
            s.Samples < Warmup || now - s.LastPrint > TimeSpan.FromSeconds(2) ||
            !complete ||
            book.MidPrice is not { } mid || mid <= 0m || book.Spread is not { } spread ||
            spread <= 0m || spread * Bps > Config.MaxSpreadBps * mid || s.Volume < 1m)
        {
            return;
        }

        // Only follow pressure when price is already moving away from the slow anchor.
        int direction = Math.Sign(s.Depth);
        if (Math.Abs(s.Depth) < Config.MinImbalance ||
            direction * s.SignedVolume < Config.MinFlow * s.Volume ||
            direction * (mid - s.Reference) * Bps < Config.ExcursionBps * s.Reference)
        {
            return;
        }

        // A strong imbalance can mean that the other side has all but vanished.
        // Require enough displayed liquidity inside the measured levels to enter.
        decimal available = direction > 0 ? _imbalance.AskSize : _imbalance.BidSize;
        if (available < _quantity.Value)
        {
            return;
        }

        OrderSide side = direction > 0 ? OrderSide.Buy : OrderSide.Sell;
        SubmitOrder(OrderFactory.Market(Config.MarketKey, side, _quantity));
    }

    private void ManageExit(Position position, OrderBook book, UnixNanos now, UnixNanos flatten)
    {
        // Test the executable side against the actual volume-weighted entry.
        Price? touch = position.IsLong ? book.BestBidPrice : book.BestAskPrice;
        if (touch is not { } price)
        {
            return;
        }

        decimal move = (position.IsLong ? 1m : -1m) * (price.Value - position.AvgPxOpen) * Bps / position.AvgPxOpen;
        _signals.Exiting |= now >= flatten || now - position.TsOpened >= TimeSpan.FromSeconds(Config.MaxHoldSeconds)
            || move <= -Config.StopBps || move >= Config.TargetBps;
        if (_signals.Exiting)
        {
            // A market order can exhaust the ladder. Keep reducing the remainder
            // on subsequent books even if the original price trigger disappears.
            ClosePosition(position, reduceOnly: true);
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        _signals.Exiting = false;
        _signals.ResumeAt = Clock.Timestamp.Add(TimeSpan.FromSeconds(Config.CooldownSeconds));
    }

    // The engine owns positions, fills, order IDs and the assembled book. BookImbalance
    // recomputes from the next full snapshot. Only path-dependent inputs live here.
    private sealed class Signals
    {
        public UnixNanos Day { get; set; }
        public UnixNanos LastPrint { get; set; }
        public UnixNanos ResumeAt { get; set; }
        public decimal LastPrice { get; set; }
        public decimal SignedVolume { get; set; }
        public decimal Volume { get; set; }
        public decimal Depth { get; set; }
        public decimal Reference { get; set; }
        public int Samples { get; set; }
        public bool Exiting { get; set; }
    }

    private sealed record Checkpoint(string Settings, int UpdateCount, Signals Signals);

    protected override IDictionary<string, byte[]> OnSave() => new Dictionary<string, byte[]>(StringComparer.Ordinal)
    {
        [StateKey] = JsonSerializer.SerializeToUtf8Bytes(
            new Checkpoint(BytexJson.Serialize(Config), _lastUpdateCount, _signals), BytexJson.Options),
    };

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (!state.TryGetValue(StateKey, out byte[]? bytes) ||
            JsonSerializer.Deserialize<Checkpoint>(bytes, BytexJson.Strict) is not { Signals: not null } saved ||
            saved.Settings != BytexJson.Serialize(Config))
        {
            throw new InvalidOperationException("Incompatible depth continuation checkpoint.");
        }

        _lastUpdateCount = saved.UpdateCount;
        _signals = saved.Signals;
    }
}
