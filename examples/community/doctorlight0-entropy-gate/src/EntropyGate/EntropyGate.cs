using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace EntropyGate;

public enum EntropyGateVariant
{
    MomentumBaseline,
    EntropyFilter,
    PersistentRegime
}

public sealed record EntropyGateConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public EntropyGateVariant Variant { get; init; } = EntropyGateVariant.EntropyFilter;

    public int AtrPeriod { get; init; } = 14;

    public int EntropyLookback { get; init; } = 48;

    public int EmbeddingDimension { get; init; } = 3;

    public int Delay { get; init; } = 1;

    public double EntropyThreshold { get; init; } = 0.65;

    public int MomentumLookback { get; init; } = 24;

    public decimal RiskFraction { get; init; } = 0.005m;

    public decimal StopAtrMultiple { get; init; } = 2m;

    public decimal DailyLossFraction { get; init; } = 0.01m;

    public int PersistenceBars { get; init; } = 3;
}

public sealed class EntropyGate : Strategy<EntropyGateConfig>
{
    private readonly AverageTrueRange _atr;
    private readonly Queue<decimal> _closes = new();
    private readonly Queue<double> _returns = new();
    private Instrument? _instrument;
    private bool _entryPending;
    private decimal _entryFilledQuantity;
    private decimal _entryNotional;
    private Bytex.Core.Model.Orders.Order? _stopOrder;
    private DateOnly? _dailyDate;
    private decimal _dayStartRealizedPnl;
    private decimal _dayStartUnrealizedPnl;
    private decimal _dayStartEquity;
    private bool _dailyLossReached;
    private double? _previousEntropy;
    private int _structuredStreak;
    private bool _exitPending;
    private bool _entryBlocked;

    public EntropyGate(EntropyGateConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.AtrPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.EntropyLookback, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MomentumLookback, 1);
        if (config.EntropyThreshold is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(config.EntropyThreshold));
        }
        if (config.RiskFraction is <= 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(config.RiskFraction));
        }
        if (config.DailyLossFraction is <= 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(config.DailyLossFraction));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(config.PersistenceBars, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.StopAtrMultiple, 0m);

        _atr = new AverageTrueRange(config.AtrPeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.IsRevision)
        {
            return;
        }

        UpdateDailyLoss(bar);

        decimal close = bar.Close.Value;
        if (_closes.Count > 0)
        {
            decimal previousClose = _closes.Last();
            if (previousClose > 0m)
            {
                _returns.Enqueue(Math.Log((double)(close / previousClose)));
                while (_returns.Count > Config.EntropyLookback)
                {
                    _returns.Dequeue();
                }
            }
        }

        _closes.Enqueue(close);
        while (_closes.Count > Config.MomentumLookback + 1)
        {
            _closes.Dequeue();
        }

        if (_closes.Count < Config.MomentumLookback + 1)
        {
            return;
        }

        decimal momentumStart = _closes.First();
        decimal momentum = momentumStart == 0m
            ? 0m
            : close / momentumStart - 1m;

        bool structured = true;
        if (Config.Variant != EntropyGateVariant.MomentumBaseline)
        {
            if (_returns.Count < Config.EntropyLookback)
            {
                return;
            }

            double entropy;
            try
            {
                entropy = PermutationEntropy.Calculate(
                    _returns.ToArray(),
                    Config.EmbeddingDimension,
                    Config.Delay);
            }
            catch (ArgumentException)
            {
                return;
            }

            structured = entropy <= Config.EntropyThreshold;
            _structuredStreak = structured ? _structuredStreak + 1 : 0;

            if (Config.Variant == EntropyGateVariant.PersistentRegime)
            {
                if (Portfolio.IsNetLong(Config.MarketKey) &&
                    !_exitPending &&
                    _previousEntropy is { } previous &&
                    entropy > previous &&
                    entropy > Config.EntropyThreshold)
                {
                    _exitPending = true;
                    CancelAllOrders(Config.MarketKey);
                    CloseAllPositions(Config.MarketKey);
                }

                structured &= _structuredStreak >= Config.PersistenceBars;
            }

            _previousEntropy = entropy;
        }
        bool positiveMomentum = momentum > 0m;
        if (structured && positiveMomentum &&
            !_entryPending &&
            !_entryBlocked &&
            !_exitPending &&
            !_dailyLossReached &&
            Portfolio.IsFlat(Config.MarketKey) &&
            Cache.OrdersOpen(marketKey: Config.MarketKey, strategyId: StrategyId).Count == 0)
        {
            SubmitRiskSizedEntry(close);
        }

        EnsureStop();
    }

    private void SubmitRiskSizedEntry(decimal close)
    {
        if (_instrument is null || !_atr.IsInitialized || close <= 0m || _atr.Value <= 0m)
        {
            return;
        }

        var account = Portfolio.Account(Config.MarketKey.Venue);
        var equity = AccountEquity(account, close);
        var free = account?.BalanceFree(_instrument.CostCurrency);
        if (equity is null || free is null)
        {
            return;
        }

        decimal riskPerUnit = _atr.Value * Config.StopAtrMultiple;
        decimal riskSizedQuantity = equity.Value * Config.RiskFraction / riskPerUnit;
        decimal takerFee = _instrument.TakerFee;
        decimal affordableQuantity = takerFee >= 1m
            ? 0m
            : free.Value.Amount / (close * (1m + takerFee));
        decimal quantityValue = Math.Min(riskSizedQuantity, affordableQuantity);
        if (_instrument.MaxQuantity is { } maxQuantity)
        {
            quantityValue = Math.Min(quantityValue, maxQuantity.Value);
        }

        var quantity = _instrument.MakeQuantity(quantityValue);
        if (quantity.Value <= 0m ||
            (_instrument.MinQuantity is { } minQuantity && quantity.Value < minQuantity.Value) ||
            (_instrument.MinNotional is { } minNotional && quantity.Value * close < minNotional.Amount))
        {
            return;
        }

        _entryPending = true;
        SubmitOrder(OrderFactory.Market(
            Config.MarketKey,
            OrderSide.Buy,
            quantity,
            tags: ["ENTRY"]));
    }

    private decimal? AccountEquity(Bytex.Core.Model.Accounts.Account? account, decimal close)
    {
        if (account is null || _instrument is null)
        {
            return null;
        }

        decimal equity = account.BalanceTotal(_instrument.CostCurrency)?.Amount ?? 0m;
        if (_instrument.BaseCurrency is { } baseCurrency &&
            !baseCurrency.Equals(_instrument.CostCurrency))
        {
            equity += (account.BalanceTotal(baseCurrency)?.Amount ?? 0m) * close;
        }

        return equity;
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        var order = Cache.Order(e.ClientOrderId);
        if (order?.Tags.Contains("CLOSE") == true)
        {
            _exitPending = false;
            _stopOrder = null;
            _entryFilledQuantity = 0m;
            _entryNotional = 0m;
        }
        else if (order?.Tags.Contains("ENTRY") == true)
        {
            _entryPending = false;
            _entryFilledQuantity += e.LastQty.Value;
            _entryNotional += e.LastQty.Value * e.LastPx.Value;
            if (order.IsOpen)
            {
                return;
            }

            SubmitAtrStop();
        }
        else if (order?.Tags.Contains("STOP") == true)
        {
            _stopOrder = null;
            _entryFilledQuantity = 0m;
            _entryNotional = 0m;
        }
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        if (e.MarketKey == Config.MarketKey)
        {
            _entryPending = false;
            var order = Cache.Order(e.ClientOrderId);
            if (order?.Tags.Contains("ENTRY") == true)
            {
                _entryBlocked = true;
            }
            else if (order?.Tags.Contains("STOP") == true)
            {
                _stopOrder = null;
            }
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        if (e.MarketKey == Config.MarketKey)
        {
            _entryPending = false;
            if (Cache.Order(e.ClientOrderId)?.Tags.Contains("ENTRY") == true)
            {
                _entryBlocked = true;
            }
        }
    }

    protected override void OnOrderDenied(OrderDenied e)
    {
        if (e.MarketKey == Config.MarketKey)
        {
            _entryPending = false;
            if (Cache.Order(e.ClientOrderId)?.Tags.Contains("ENTRY") == true)
            {
                _entryBlocked = true;
            }
        }
    }

    protected override void OnReset()
    {
        base.OnReset();
        _entryBlocked = false;
        _entryPending = false;
        _exitPending = false;
        _structuredStreak = 0;
        _previousEntropy = null;
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.MarketKey == Config.MarketKey)
        {
            _exitPending = false;
            _stopOrder = null;
            _entryFilledQuantity = 0m;
            _entryNotional = 0m;
        }
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }

    private void SubmitAtrStop()
    {
        if (_instrument is null ||
            _entryFilledQuantity <= 0m ||
            _entryNotional <= 0m ||
            !_atr.IsInitialized)
        {
            return;
        }

        decimal averageEntry = _entryNotional / _entryFilledQuantity;
        decimal stopPrice = averageEntry - _atr.Value * Config.StopAtrMultiple;
        if (stopPrice <= 0m)
        {
            return;
        }

        var stopQuantity = _instrument.MakeQuantity(_entryFilledQuantity);
        if (stopQuantity.Value <= 0m)
        {
            return;
        }

        _stopOrder = OrderFactory.StopMarket(
            Config.MarketKey,
            OrderSide.Sell,
            stopQuantity,
            _instrument.MakePrice(stopPrice),
            reduceOnly: true,
            tags: ["STOP"]);
        SubmitOrder(_stopOrder);
    }

    private void UpdateDailyLoss(Bar bar)
    {
        DateOnly day = DateOnly.FromDateTime(bar.EventTime.ToDateTimeUtc());
        decimal realizedPnl = Portfolio.RealizedPnl(Config.MarketKey)?.Amount ?? 0m;
        decimal unrealizedPnl = Portfolio.UnrealizedPnl(Config.MarketKey)?.Amount ?? 0m;

        if (_dailyDate != day)
        {
            _dailyDate = day;
            _dayStartRealizedPnl = realizedPnl;
            _dayStartUnrealizedPnl = unrealizedPnl;
            _dayStartEquity = AccountEquity(
                Portfolio.Account(Config.MarketKey.Venue),
                bar.Close.Value) ?? 0m;
            _dailyLossReached = false;
            return;
        }

        decimal dailyPnl =
            realizedPnl - _dayStartRealizedPnl +
            unrealizedPnl - _dayStartUnrealizedPnl;
        decimal lossLimit = _dayStartEquity * Config.DailyLossFraction;
        _dailyLossReached = lossLimit > 0m && dailyPnl <= -lossLimit;
    }

    private void EnsureStop()
    {
        if (!Portfolio.IsNetLong(Config.MarketKey) || _entryFilledQuantity <= 0m)
        {
            return;
        }

        if (_stopOrder is not null &&
            Cache.Order(_stopOrder.ClientOrderId) is not { IsClosed: true })
        {
            return;
        }

        _stopOrder = null;
        SubmitAtrStop();
    }
}
