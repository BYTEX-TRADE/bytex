using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.KeltnerCompressionBreakout;

public sealed record KeltnerCompressionBreakoutConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }
    public required CandleSeries CandleSeries { get; init; }
    public decimal StartingEquity { get; init; } = 10_000m;
    public decimal RiskPerTrade { get; init; } = 0.005m;
    public decimal MaxExposureFraction { get; init; } = 0.20m;
    public decimal MaxDrawdownFraction { get; init; } = 0.08m;
    public int EmaPeriod { get; init; } = 20;
    public int AtrPeriod { get; init; } = 14;
    public int CompressionLookback { get; init; } = 20;
    public decimal MaxChannelWidthFraction { get; init; } = 0.008m;
    public decimal KeltnerAtrMultiple { get; init; } = 1.5m;
    public int RocPeriod { get; init; } = 10;
    public decimal MinimumRoc { get; init; } = 0.003m;
    public int CmoPeriod { get; init; } = 14;
    public decimal MinimumCmo { get; init; } = 20m;
    public decimal StopAtrMultiple { get; init; } = 2.5m;
    public decimal EstimatedFeeRate { get; init; } = 0.001m;
}

/// <summary>
/// Long-only breakout after a recent narrow Keltner channel. Signals and risk
/// checks use completed candles; entries and exits are market orders.
/// </summary>
public sealed class KeltnerCompressionBreakout : Strategy<KeltnerCompressionBreakoutConfig>
{
    private readonly List<decimal> _closes = new();
    private Instrument? _instrument;
    private decimal _ema;
    private decimal _atr;
    private decimal _atrSeedSum;
    private int _atrSamples;
    private int _barsSeen;
    private decimal? _lastClose;
    private decimal _previousUpper;
    private int _squeezeBarsRemaining;
    private decimal _positionQuantity;
    private decimal _averageEntry;
    private decimal _highestClose;
    private decimal _trailingStop;
    private decimal _realizedPnl;
    private decimal _peakEquity;
    private ClientOrderId? _pendingOrderId;
    private bool _halted;
    private bool _unmanagedStartupPosition;

    public KeltnerCompressionBreakout(KeltnerCompressionBreakoutConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.CandleSeries.MarketKey != config.MarketKey)
        {
            throw new ArgumentException("CandleSeries must use the configured MarketKey.", nameof(config));
        }

        if (config.StartingEquity <= 0m
            || config.RiskPerTrade <= 0m || config.RiskPerTrade > 1m
            || config.MaxExposureFraction <= 0m || config.MaxExposureFraction > 1m
            || config.MaxDrawdownFraction <= 0m || config.MaxDrawdownFraction >= 1m
            || config.EmaPeriod < 2 || config.AtrPeriod < 2
            || config.CompressionLookback < 1 || config.RocPeriod < 1 || config.CmoPeriod < 1
            || config.MaxChannelWidthFraction <= 0m || config.KeltnerAtrMultiple <= 0m
            || config.MinimumCmo < -100m || config.MinimumCmo > 100m
            || config.StopAtrMultiple <= 0m
            || config.EstimatedFeeRate < 0m || config.EstimatedFeeRate >= 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "One or more strategy parameters are outside their valid range.");
        }

        _peakEquity = config.StartingEquity;
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found; strategy remains idle.", Config.MarketKey);
            return;
        }

        // Do not manage a position whose entry basis predates this strategy.
        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            _unmanagedStartupPosition = true;
            Log.LogError("Position already exists for {MarketKey}; strategy remains idle.", Config.MarketKey);
            return;
        }

        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null
            || _unmanagedStartupPosition
            || bar.CandleSeries != Config.CandleSeries
            || bar.IsRevision)
        {
            return;
        }

        decimal close = bar.Close.Value;
        decimal high = bar.High.Value;
        decimal low = bar.Low.Value;
        if (close <= 0m)
        {
            return;
        }

        decimal? priorClose = _lastClose;
        decimal priorUpper = _previousUpper;
        decimal trueRange = priorClose is decimal previous
            ? Math.Max(high - low, Math.Max(Math.Abs(high - previous), Math.Abs(low - previous)))
            : high - low;

        if (_barsSeen == 0)
        {
            _ema = close;
        }
        else
        {
            decimal alpha = 2m / (Config.EmaPeriod + 1m);
            _ema += alpha * (close - _ema);
        }

        _barsSeen++;
        if (_atrSamples < Config.AtrPeriod)
        {
            _atrSeedSum += trueRange;
            _atrSamples++;
            if (_atrSamples == Config.AtrPeriod)
            {
                _atr = _atrSeedSum / Config.AtrPeriod;
            }
        }
        else
        {
            _atr = ((_atr * (Config.AtrPeriod - 1m)) + trueRange) / Config.AtrPeriod;
        }

        _closes.Add(close);
        int requiredHistory = Math.Max(Config.RocPeriod, Config.CmoPeriod) + 1;
        if (_closes.Count > requiredHistory)
        {
            _closes.RemoveAt(0);
        }

        _lastClose = close;
        if (_atrSamples < Config.AtrPeriod
            || _barsSeen < Config.EmaPeriod
            || _closes.Count < requiredHistory)
        {
            _previousUpper = _atr > 0m ? _ema + Config.KeltnerAtrMultiple * _atr : 0m;
            return;
        }

        decimal upper = _ema + Config.KeltnerAtrMultiple * _atr;
        _previousUpper = upper;
        decimal roc = close / _closes[_closes.Count - 1 - Config.RocPeriod] - 1m;
        decimal cmo = CalculateCmo();

        decimal channelWidth = (2m * Config.KeltnerAtrMultiple * _atr) / _ema;
        bool withinCompressionWindow;
        if (channelWidth <= Config.MaxChannelWidthFraction)
        {
            _squeezeBarsRemaining = Config.CompressionLookback;
            withinCompressionWindow = true;
        }
        else if (_squeezeBarsRemaining > 0)
        {
            withinCompressionWindow = true;
            _squeezeBarsRemaining--;
        }
        else
        {
            withinCompressionWindow = false;
        }

        bool crossedUpper = priorClose is decimal oldClose
            && priorUpper > 0m
            && oldClose <= priorUpper
            && close > upper;

        decimal equity = EquityAt(close);
        _peakEquity = Math.Max(_peakEquity, equity);
        decimal drawdown = _peakEquity > 0m ? (_peakEquity - equity) / _peakEquity : 1m;
        if (drawdown >= Config.MaxDrawdownFraction)
        {
            _halted = true;
        }

        if (_halted)
        {
            CancelOpenEntryOrder();
            SubmitExit();
            return;
        }

        if (HasOpenPendingOrder())
        {
            return;
        }

        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            if (Portfolio.IsNetLong(Config.MarketKey) && _positionQuantity > 0m)
            {
                _highestClose = Math.Max(_highestClose, close);
                _trailingStop = Math.Max(_trailingStop, _highestClose - Config.StopAtrMultiple * _atr);
                if (close <= _trailingStop || (close < _ema && cmo <= 0m))
                {
                    SubmitExit();
                }
            }

            return;
        }

        if (!_halted
            && withinCompressionWindow
            && crossedUpper
            && roc >= Config.MinimumRoc
            && cmo >= Config.MinimumCmo)
        {
            SubmitEntry(close, _atr);
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.MarketKey != Config.MarketKey || _instrument is null)
        {
            return;
        }

        decimal quantity = e.LastQty.Value;
        decimal price = e.LastPx.Value;
        decimal commission = CommissionInQuote(e, price, quantity);
        if (e.OrderSide == OrderSide.Buy)
        {
            decimal oldQuantity = _positionQuantity;
            decimal newQuantity = oldQuantity + quantity;
            _averageEntry = oldQuantity == 0m
                ? price
                : ((_averageEntry * oldQuantity) + (price * quantity)) / newQuantity;
            _positionQuantity = newQuantity;
            _realizedPnl -= commission;
            if (oldQuantity == 0m)
            {
                _highestClose = price;
                _trailingStop = price - Config.StopAtrMultiple * _atr;
            }
        }
        else if (e.OrderSide == OrderSide.Sell)
        {
            decimal closedQuantity = Math.Min(_positionQuantity, quantity);
            _realizedPnl += (price - _averageEntry) * closedQuantity - commission;
            _positionQuantity = Math.Max(0m, _positionQuantity - closedQuantity);
            if (_positionQuantity == 0m)
            {
                _averageEntry = 0m;
                _highestClose = 0m;
                _trailingStop = 0m;
            }
        }

        if (_pendingOrderId == e.ClientOrderId && Cache.Order(e.ClientOrderId) is not { IsOpen: true })
        {
            _pendingOrderId = null;
        }
    }

    protected override void OnOrderDenied(OrderDenied e) => ClearPending(e.ClientOrderId);
    protected override void OnOrderRejected(OrderRejected e) => ClearPending(e.ClientOrderId);
    protected override void OnOrderCanceled(OrderCanceled e) => ClearPending(e.ClientOrderId);
    protected override void OnOrderExpired(OrderExpired e) => ClearPending(e.ClientOrderId);

    protected override void OnStop()
    {
        if (_instrument is null || _unmanagedStartupPosition)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            CloseAllPositions(Config.MarketKey);
        }
    }

    private decimal CalculateCmo()
    {
        decimal gains = 0m;
        decimal losses = 0m;
        int first = _closes.Count - Config.CmoPeriod;
        for (int i = first; i < _closes.Count; i++)
        {
            decimal change = _closes[i] - _closes[i - 1];
            if (change > 0m)
            {
                gains += change;
            }
            else
            {
                losses -= change;
            }
        }

        decimal total = gains + losses;
        return total == 0m ? 0m : 100m * (gains - losses) / total;
    }

    private decimal CommissionInQuote(OrderFilled fill, decimal price, decimal quantity)
    {
        if (_instrument is null)
        {
            return price * quantity * Config.EstimatedFeeRate;
        }

        if (fill.Commission.Currency.Equals(_instrument.QuoteCurrency))
        {
            return fill.Commission.Amount;
        }

        if (_instrument.BaseCurrency is { } baseCurrency && fill.Commission.Currency.Equals(baseCurrency))
        {
            return fill.Commission.Amount * price;
        }

        return price * quantity * Config.EstimatedFeeRate;
    }

    private decimal EquityAt(decimal mark) =>
        Config.StartingEquity + _realizedPnl + (_positionQuantity * (mark - _averageEntry));

    private void SubmitEntry(decimal close, decimal atr)
    {
        if (_instrument is null || atr <= 0m)
        {
            return;
        }

        decimal equity = EquityAt(close);
        if (equity <= 0m)
        {
            _halted = true;
            return;
        }

        decimal stopDistance = Config.StopAtrMultiple * atr;
        decimal estimatedRoundTripLossPerUnit = stopDistance
            + (close + Math.Max(0m, close - stopDistance)) * Config.EstimatedFeeRate;
        if (estimatedRoundTripLossPerUnit <= 0m)
        {
            return;
        }

        decimal riskBudget = equity * Config.RiskPerTrade;
        decimal maxNotional = equity * Config.MaxExposureFraction;
        decimal rawQuantity = Math.Min(riskBudget / estimatedRoundTripLossPerUnit, maxNotional / close);
        Quantity quantity = _instrument.MakeQuantity(rawQuantity);
        if (quantity.IsZero
            || quantity.Value * estimatedRoundTripLossPerUnit > riskBudget
            || quantity.Value * close > maxNotional)
        {
            return;
        }

        var order = OrderFactory.Market(Config.MarketKey, OrderSide.Buy, quantity);
        _pendingOrderId = order.ClientOrderId;
        SubmitOrder(order);
    }

    private void CancelOpenEntryOrder()
    {
        if (_pendingOrderId is ClientOrderId id
            && Cache.Order(id) is { IsClosed: false, Side: OrderSide.Buy } openEntry)
        {
            CancelOrder(openEntry);
        }
    }

    private void SubmitExit()
    {
        if (_instrument is null || _positionQuantity <= 0m || HasOpenPendingOrder())
        {
            return;
        }

        Quantity quantity = _instrument.MakeQuantity(_positionQuantity);
        if (quantity.IsZero)
        {
            return;
        }

        var order = OrderFactory.Market(Config.MarketKey, OrderSide.Sell, quantity, reduceOnly: true);
        _pendingOrderId = order.ClientOrderId;
        SubmitOrder(order);
    }

    private bool HasOpenPendingOrder()
    {
        if (_pendingOrderId is not ClientOrderId id)
        {
            return false;
        }

        if (Cache.Order(id) is { IsClosed: false })
        {
            return true;
        }

        _pendingOrderId = null;
        return false;
    }

    private void ClearPending(ClientOrderId id)
    {
        if (_pendingOrderId == id)
        {
            _pendingOrderId = null;
        }
    }
}
