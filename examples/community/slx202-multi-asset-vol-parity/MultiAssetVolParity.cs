// SPDX-License-Identifier: Apache-2.0
using System.Globalization;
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

namespace Slx202.MultiAssetVolParity;

/// <summary>One cash book with independent trend exits and a shared drawdown budget.</summary>
public sealed class MultiAssetVolParity : Strategy<MultiAssetVolParityConfig>
{
    // This order defines both the snapshot layout and the tie-break for allocating available cash.
    private static readonly CandleSeries[] _series =
    [
        CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider"),
        CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider"),
        CandleSeries.Parse("bx-candle:v2/BINANCE/SOLUSDT/hour/4/last/provider"),
    ];

    private readonly Signal[] _signals;
    private Instrument[] _assets = [];
    private Book _book = new();

    public MultiAssetVolParity(MultiAssetVolParityConfig config)
        : base(config)
    {
        config.Validate();
        _signals = _series.Select(_ => new Signal(config)).ToArray();
    }

    protected override void OnStart()
    {
        _assets = _series.Select(s => Cache.Instrument(s.MarketKey)
            ?? throw new InvalidOperationException($"Missing catalog instrument {s.MarketKey}.")).ToArray();
        foreach (CandleSeries series in _series)
        {
            SubscribeBars(series);
        }
    }

    protected override void OnStop()
    {
        foreach (CandleSeries series in _series)
        {
            UnsubscribeBars(series);
        }
    }

    protected override void OnBar(Bar bar)
    {
        int index = Array.IndexOf(_series, bar.CandleSeries);
        long time = bar.EventTime.Value;
        if (index < 0 || bar.IsRevision || bar.Close.Value <= 0m || time <= _book.LastTime)
        {
            return;
        }

        // The time-ordered merge can deliver any permutation within a timestamp.
        // A newer valid observation discards the entire incomplete triple.
        if (_book.Pending is null || time > _book.Pending.Time)
        {
            _book.Pending = new Frame(time, new Prices[_series.Length]);
        }

        Frame frame = _book.Pending;
        if (frame.Time != time || frame.Legs[index].Close > 0m)
        {
            return;
        }

        frame.Legs[index] = new Prices(bar.High.Value, bar.Low.Value, bar.Close.Value);
        if (frame.Legs.Any(p => p.Close == 0m))
        {
            return;
        }

        _book.Pending = null;
        _book.History.Add(frame);
        UpdateSignals(frame);
        Allocate(frame.Legs);
    }

    private void UpdateSignals(Frame frame)
    {
        for (int i = 0; i < _signals.Length; i++)
        {
            _signals[i].Update(frame.Legs[i]);
        }
    }

    private void Allocate(Prices[] prices)
    {
        Account account = Cache.AccountForVenue(_assets[0].Venue)
            ?? throw new InvalidOperationException("A dedicated Binance spot account is required.");
        Currency quote = _assets[0].QuoteCurrency;
        decimal equity = account.BalanceTotal(quote)?.Amount ?? 0m;
        var positions = new Position?[_assets.Length];
        Span<decimal> values = stackalloc decimal[_assets.Length];
        Span<decimal> scores = stackalloc decimal[_assets.Length];
        decimal sum = 0m;
        for (int i = 0; i < _assets.Length; i++)
        {
            positions[i] = Cache.PositionsOpen(marketKey: _assets[i].Id, strategyId: StrategyId).SingleOrDefault();
            decimal close = prices[i].Close;
            values[i] = (positions[i]?.Quantity.Value ?? 0m) * close;
            equity += values[i];
            scores[i] = UpdateRiskAndScore(i, close, positions[i] is not null);
            sum += scores[i];
        }

        if (equity <= 0m)
        {
            return;
        }

        _book.HighWater = Math.Max(_book.HighWater, equity);
        decimal drawdown = 1m - equity / _book.HighWater;
        bool cut = !_book.Defensive && drawdown >= Config.DrawdownTrigger;
        _book.Defensive = cut || (_book.Defensive && drawdown > Config.RecoveryDrawdown);
        decimal scale = _book.Defensive ? Config.DefensiveScale : 1m;
        bool scheduled = _book.History.Count % Config.RebalanceBars == 0;

        // Freeze the pre-trade marks. Sell every exit and overweight before any addition.
        Span<decimal> buys = stackalloc decimal[_assets.Length];
        buys.Clear();
        for (int i = 0; i < _assets.Length; i++)
        {
            if (Busy(i))
            {
                continue;
            }

            if (scores[i] == 0m)
            {
                if (positions[i] is { } position)
                {
                    ClosePosition(position, timeInForce: TimeInForce.Ioc);
                }

                continue;
            }

            if (!scheduled && !cut)
            {
                continue;
            }

            decimal weight = Math.Min(Config.AssetCap, Config.GrossLimit * scores[i] / sum);
            decimal delta = equity * scale * weight - values[i];
            if (delta < 0m && positions[i] is { } held && (cut || -delta >= equity * Config.Drift))
            {
                Quantity quantity = Size(_assets[i], -delta, prices[i].Close);
                if (!quantity.IsZero)
                {
                    SubmitOrder(OrderFactory.Market(_assets[i].Id, OrderSide.Sell, quantity,
                        TimeInForce.Ioc, reduceOnly: true), held.Id);
                }
            }
            else if (scheduled && !cut && delta > 0m && delta >= equity * Config.Drift)
            {
                buys[i] = delta;
            }
        }

        if (scheduled && !cut)
        {
            decimal reserve = equity * (1m - scale * Config.GrossLimit);
            Buy(prices, buys, (account.BalanceFree(quote)?.Amount ?? 0m) - reserve);
        }
    }

    private void Buy(Prices[] prices, ReadOnlySpan<decimal> buys, decimal budget)
    {
        // Spend only confirmed free funds. Reserve fees locally even if fills arrive asynchronously.
        for (int i = 0; i < _assets.Length && budget > 0m; i++)
        {
            if (buys[i] == 0m)
            {
                continue;
            }

            Instrument asset = _assets[i];
            decimal cost = 1m + asset.TakerFee;
            Quantity quantity = Size(asset, Math.Min(buys[i], budget / cost), prices[i].Close);
            if (!quantity.IsZero)
            {
                budget -= quantity.Value * prices[i].Close * cost;
                SubmitOrder(OrderFactory.Market(asset.Id, OrderSide.Buy, quantity, TimeInForce.Ioc));
            }
        }
    }

    private bool Busy(int i) =>
        Cache.OrdersOpenCount(marketKey: _assets[i].Id, strategyId: StrategyId) != 0
        || Cache.OrdersInflight(marketKey: _assets[i].Id, strategyId: StrategyId).Count != 0;

    // A fresh entry needs price confirmation. A held leg can ride a pullback to the fast EMA.
    private decimal UpdateRiskAndScore(int i, decimal close, bool held)
    {
        Signal signal = _signals[i];
        if (held)
        {
            _book.Stops[i] = Math.Max(_book.Stops[i], close - Config.StopAtr * signal.Atr.Value);
            // A partial IOC exit must keep trying on subsequent closes until the leg is flat.
            _book.Exiting[i] |= !signal.Uptrend || close <= _book.Stops[i];
        }

        if (!signal.Uptrend || _book.Exiting[i] || (!held && close <= signal.Fast.Value))
        {
            return 0m;
        }

        return close / signal.Atr.Value; // 1 / (ATR / close)
    }

    protected override void OnPositionOpened(PositionOpened e)
    {
        int i = Array.FindIndex(_series, s => s.MarketKey == e.MarketKey);
        if (i >= 0)
        {
            _book.Stops[i] = e.AvgPxOpen - Config.StopAtr * _signals[i].Atr.Value;
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        int i = Array.FindIndex(_series, s => s.MarketKey == e.MarketKey);
        if (i >= 0)
        {
            _book.Stops[i] = 0m;
            _book.Exiting[i] = false;
        }
    }

    private static Quantity Size(Instrument asset, decimal notional, decimal close)
    {
        decimal amount = Math.Min(notional, asset.MaxNotional?.Amount ?? notional) / close;
        Quantity lots = asset.MakeQuantity(Math.Min(amount, asset.MaxQuantity?.Value ?? amount), roundDown: true);
        return lots.Value < (asset.MinQuantity?.Value ?? 0m) || lots.Value * close < (asset.MinNotional?.Amount ?? 0m)
            ? Quantity.Zero(asset.SizePrecision) : lots;
    }

    private sealed class Signal(MultiAssetVolParityConfig config)
    {
        public ExponentialMovingAverage Fast { get; } = new(config.FastPeriod);

        public ExponentialMovingAverage Slow { get; } = new(config.SlowPeriod);

        public AverageTrueRange Atr { get; } = new(14);

        public bool Uptrend => Slow.IsInitialized && Atr.IsInitialized && Atr.Value > 0m && Fast.Value > Slow.Value;

        public void Update(Prices prices)
        {
            Fast.UpdateRaw(prices.Close);
            Slow.UpdateRaw(prices.Close);
            Atr.Update(prices.High, prices.Low, prices.Close);
        }
    }

    private readonly record struct Prices(decimal High, decimal Low, decimal Close);

    private sealed record Frame(long Time, Prices[] Legs);

    private sealed class Book
    {
        public List<Frame> History { get; init; } = [];

        public long LastTime => History.Count == 0 ? 0 : History[^1].Time;

        public Frame? Pending { get; set; }

        public decimal HighWater { get; set; }

        public bool Defensive { get; set; }

        public decimal[] Stops { get; init; } = new decimal[_series.Length];

        public bool[] Exiting { get; init; } = new bool[_series.Length];
    }

    // Invariant JSON decimal tokens retain the original inputs to both recursive smoothers.
    protected override IDictionary<string, byte[]> OnSave() => new Dictionary<string, byte[]>(StringComparer.Ordinal)
    {
        ["settings"] = JsonSerializer.SerializeToUtf8Bytes(Config, BytexJson.Options),
        ["portfolio-v1"] = JsonSerializer.SerializeToUtf8Bytes(_book),
    };

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (!state.TryGetValue("portfolio-v1", out byte[]? bytes)
            || !state.TryGetValue("settings", out byte[]? settings)
            || !settings.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(Config, BytexJson.Options)))
        {
            throw new InvalidOperationException("Portfolio snapshot version or settings mismatch.");
        }

        Book book = JsonSerializer.Deserialize<Book>(bytes) ?? throw new JsonException();
        if (book.Stops.Length != _series.Length || book.Exiting.Length != _series.Length || book.HighWater < 0m
            || (book.Pending is { } p && (p.Time <= book.LastTime || p.Legs.Length != _series.Length
                || p.Legs.Any(x => x.Close < 0m) || p.Legs.All(x => x.Close == 0m) || p.Legs.All(x => x.Close > 0m))))
        {
            throw new JsonException("Inconsistent portfolio snapshot.");
        }

        long previous = 0;
        foreach (Frame frame in book.History)
        {
            if (frame.Time <= previous || frame.Legs.Length != _series.Length || frame.Legs.Any(x => x.Close <= 0m))
            {
                throw new JsonException(string.Create(CultureInfo.InvariantCulture, $"Invalid close at {frame.Time}."));
            }

            previous = frame.Time;
        }

        // Validate the entire input before replacing live indicator state.
        ResetSignals();
        foreach (Frame frame in book.History)
        {
            UpdateSignals(frame);
        }

        _book = book;
    }

    protected override void OnReset()
    {
        base.OnReset();
        _book = new Book();
        ResetSignals();
    }

    private void ResetSignals()
    {
        for (int i = 0; i < _signals.Length; i++)
        {
            _signals[i] = new Signal(Config);
        }
    }
}
