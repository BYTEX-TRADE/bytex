using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;

namespace Bytex.Community.FundingShockReversal;

public sealed record FundingShockReversalConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }
    public required CandleSeries CandleSeries { get; init; }
    public decimal TailFraction { get; init; } = 0.10m;
    public int BreakoutBars { get; init; } = 8;
    public int SignalMinutes { get; init; } = 120;
    public int AtrPeriod { get; init; } = 14;
    public decimal StopAtr { get; init; } = 2m;
    public decimal TargetAtr { get; init; } = 3m;
    public int MaxHoldingBars { get; init; } = 48;
    public decimal RiskPerTrade { get; init; } = 0.005m;
    public decimal MaxExposureFraction { get; init; } = 0.50m;
    public decimal MaxDrawdownFraction { get; init; } = 0.10m;
    public bool UseFundingFilter { get; init; } = true;
    public bool UseTailFilter { get; init; } = true;
    public bool UseProfitTarget { get; init; } = true;
    public bool UseTimeExit { get; init; } = true;
}

/// <summary>Fade crowded linear perpetuals only after a post-settlement price break.</summary>
public sealed class FundingShockReversal : Strategy<FundingShockReversalConfig>
{
    private const int History = 90;
    private const long SlotNanos = 480L * UnixNanos.NanosPerMinute;
    private static readonly TimeSpan BarLength = TimeSpan.FromMinutes(15);
    private readonly Queue<decimal> _rates = new();
    private readonly Queue<Bar> _range = new();
    private readonly AverageTrueRange _atr;
    private Instrument? _instrument;
    private UnixNanos? _lastBar;
    private long? _lastSlot;
    private UnixNanos? _settled;
    private bool _allowLong;
    private bool _allowShort;
    private bool _attempted;
    private ClientOrderId? _pending;
    private decimal _entryAtr;
    private decimal _peakEquity;
    private bool _exitRequested;
    private bool _halted;

    public FundingShockReversal(FundingShockReversalConfig config) : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.CandleSeries.MarketKey != config.MarketKey || !config.CandleSeries.IsProvider
            || config.CandleSeries.Spec != new SamplingRule(15, SamplingMethod.Minute, PriceType.Last))
        {
            throw new ArgumentException("Expected provider 15-minute last-price bars for the configured market.", nameof(config));
        }

        if (config.TailFraction <= 0m || config.TailFraction >= 0.5m
            || config.BreakoutBars < 1 || config.SignalMinutes < 15 || config.SignalMinutes >= 480
            || config.AtrPeriod < 1 || config.StopAtr <= 0m || config.TargetAtr <= 0m
            || config.MaxHoldingBars < 1 || config.RiskPerTrade <= 0m || config.RiskPerTrade > 1m
            || config.MaxExposureFraction <= 0m || config.MaxExposureFraction > 1m
            || config.MaxDrawdownFraction <= 0m || config.MaxDrawdownFraction >= 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Invalid signal or risk parameters.");
        }

        _atr = new AverageTrueRange(config.AtrPeriod);
    }

    protected override void OnStart()
    {
        Instrument instrument = Cache.Instrument(Config.MarketKey)
            ?? throw new InvalidOperationException($"Missing instrument {Config.MarketKey}.");
        if (instrument.InstrumentClass != InstrumentClass.Swap || instrument.IsInverse
            || instrument.Multiplier.Value != 1m || !instrument.QuoteCurrency.Equals(instrument.SettlementCurrency))
        {
            throw new InvalidOperationException("Expected a unit-multiplier linear perpetual settled in the quote currency.");
        }

        if (!Portfolio.IsFlat(Config.MarketKey) || Cache.OrdersOpen(marketKey: Config.MarketKey).Count != 0)
        {
            throw new InvalidOperationException("Start with a flat market and no working orders.");
        }

        _instrument = instrument;
        SubscribeFundingRates(Config.MarketKey);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _rates.Clear();
        _range.Clear();
        _atr.Reset();
        _instrument = null;
        _lastBar = null;
        _lastSlot = null;
        _settled = null;
        _allowLong = _allowShort = _attempted = false;
        _pending = null;
        _entryAtr = _peakEquity = 0m;
        _exitRequested = _halted = false;
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        if (update.MarketKey != Config.MarketKey)
        {
            return;
        }

        // These archives contain settlements, one per UTC 8h slot, never indicative rates.
        long slot = update.EventTime.Value / SlotNanos;
        if (_lastSlot is long previous && slot <= previous)
        {
            return;
        }

        _lastSlot = slot;
        _settled = update.EventTime;
        _attempted = false;
        _allowLong = _allowShort = false;
        if (_rates.Count == History)
        {
            // Both nearest ranks use only the 90 earlier settlements, even in the control runs.
            decimal[] sorted = _rates.ToArray();
            Array.Sort(sorted);
            decimal lower = sorted[(int)decimal.Ceiling(History * Config.TailFraction) - 1];
            decimal upper = sorted[(int)decimal.Ceiling(History * (1m - Config.TailFraction)) - 1];
            _allowLong = !Config.UseFundingFilter
                || (update.Rate < 0m && (!Config.UseTailFilter || update.Rate <= lower));
            _allowShort = !Config.UseFundingFilter
                || (update.Rate > 0m && (!Config.UseTailFilter || update.Rate >= upper));
            _rates.Dequeue();
        }

        _rates.Enqueue(update.Rate);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is not { } instrument || bar.CandleSeries != Config.CandleSeries
            || bar.IsRevision || (_lastBar is { } last && bar.EventTime <= last))
        {
            return;
        }

        _lastBar = bar.EventTime;
        _atr.Update(bar);
        decimal close = bar.Close.Value;
        bool breaksUp = _range.Count == Config.BreakoutBars && close > _range.Max(b => b.High.Value);
        bool breaksDown = _range.Count == Config.BreakoutBars && close < _range.Min(b => b.Low.Value);
        _range.Enqueue(bar);
        if (_range.Count > Config.BreakoutBars)
        {
            _range.Dequeue();
        }

        Position? position = Cache.PositionsOpen(marketKey: Config.MarketKey, strategyId: StrategyId).SingleOrDefault();
        if (Portfolio.Account(Config.MarketKey.Venue) is not MarginAccount account
            || account.BalanceTotal(instrument.SettlementCurrency) is not { } balance)
        {
            throw new InvalidOperationException("A funded margin account in the settlement currency is required.");
        }

        // The wallet already includes realized trades, commissions and funding.
        decimal equity = balance.Amount + (position?.UnrealizedPnl(bar.Close).Amount ?? 0m);
        _peakEquity = Math.Max(_peakEquity, equity);
        if (equity <= _peakEquity * (1m - Config.MaxDrawdownFraction))
        {
            _halted = true;
        }

        bool working = _pending is { } id && Cache.Order(id) is { IsClosed: false };
        if (position is not null)
        {
            decimal move = position.IsLong ? close - position.AvgPxOpen : position.AvgPxOpen - close;
            if (_halted || move <= -Config.StopAtr * _entryAtr
                || (Config.UseProfitTarget && move >= Config.TargetAtr * _entryAtr)
                || (Config.UseTimeExit && bar.EventTime - position.TsOpened >= TimeSpan.FromMinutes(15d * Config.MaxHoldingBars)))
            {
                _exitRequested = true;
            }

            if (_exitRequested && !working)
            {
                // A failed or canceled exit is retried for the actual remainder on the next bar.
                var exit = OrderFactory.Market(Config.MarketKey, position.IsLong ? OrderSide.Sell : OrderSide.Buy,
                    position.Quantity, timeInForce: TimeInForce.Gtc, reduceOnly: true);
                _pending = exit.ClientOrderId;
                SubmitOrder(exit, position.Id);
            }

            return;
        }

        _exitRequested = false;
        if (working || _halted || _attempted || !_atr.IsInitialized || _atr.Value <= 0m
            || _settled is not { } settled || bar.EventTime - BarLength < settled
            || bar.EventTime > settled + TimeSpan.FromMinutes(Config.SignalMinutes))
        {
            return;
        }

        if ((_allowLong && breaksUp) || (_allowShort && breaksDown))
        {
            Enter(instrument, bar, equity, breaksUp ? OrderSide.Buy : OrderSide.Sell);
        }
    }

    private void Enter(Instrument instrument, Bar bar, decimal equity, OrderSide side)
    {
        decimal high = bar.High.Value;
        decimal distance = Config.StopAtr * _atr.Value;
        decimal lossPerUnit = distance + (2m * high + distance) * instrument.TakerFee;
        if (bar.Low.Value <= 0m || high <= 0m || lossPerUnit <= 0m)
        {
            return;
        }

        decimal budget = equity * Config.RiskPerTrade;
        decimal cap = Math.Min(equity * Config.MaxExposureFraction, instrument.MaxNotional?.Amount ?? decimal.MaxValue);
        decimal size = Math.Min(budget / lossPerUnit, cap / high);
        Quantity quantity = instrument.MakeQuantity(Math.Min(size, instrument.MaxQuantity?.Value ?? decimal.MaxValue));
        if (quantity.IsZero || quantity.Value < (instrument.MinQuantity?.Value ?? 0m)
            || quantity.Value * bar.Low.Value < (instrument.MinNotional?.Amount ?? 0m)
            || quantity.Value * high > cap || quantity.Value * lossPerUnit > budget)
        {
            return;
        }

        var entry = OrderFactory.Market(Config.MarketKey, side, quantity, timeInForce: TimeInForce.Ioc);
        _attempted = true;
        _entryAtr = _atr.Value;
        _pending = entry.ClientOrderId;
        SubmitOrder(entry);
    }
}
