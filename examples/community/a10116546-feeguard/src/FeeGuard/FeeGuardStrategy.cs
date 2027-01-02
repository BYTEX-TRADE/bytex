using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.FeeGuard;

public sealed record FeeGuardConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>
    /// Strategy variant: BuyAndHold, DailyFixed, FixedBand, or FeeGuard.
    /// </summary>
    public string Mode { get; init; } = "FeeGuard";

    /// <summary>
    /// Target BTC allocation weight in [0, 1]. Default is 50%.
    /// </summary>
    public decimal TargetBtcWeight { get; init; } = 0.50m;

    /// <summary>
    /// Fixed drift threshold used by FixedBand mode (e.g. 0.03 = +/-3%).
    /// </summary>
    public decimal FixedBandWidth { get; init; } = 0.03m;

    /// <summary>
    /// Base half-width of the FeeGuard no-trade band.
    /// </summary>
    public decimal BaseBandWidth { get; init; } = 0.015m;

    /// <summary>
    /// Multiplier applied to single-side taker fee rate when computing the no-trade band.
    /// </summary>
    public decimal FeeMultiplier { get; init; } = 12.0m;

    /// <summary>
    /// Multiplier applied to normalized ATR (ATR / close) when widening the no-trade band.
    /// </summary>
    public decimal VolMultiplier { get; init; } = 1.5m;

    /// <summary>
    /// Lower bound on the dynamic no-trade band half-width.
    /// </summary>
    public decimal MinBandWidth { get; init; } = 0.015m;

    /// <summary>
    /// Upper bound on the dynamic no-trade band half-width.
    /// </summary>
    public decimal MaxBandWidth { get; init; } = 0.08m;

    /// <summary>
    /// Fraction of the band retained after rebalancing (0 = full rebalance to target, 0.5 = trade to half-band edge).
    /// </summary>
    public decimal RebalanceTargetFraction { get; init; } = 0.50m;

    /// <summary>
    /// Wilder ATR period (in bars) for normalized volatility estimation.
    /// </summary>
    public int AtrPeriod { get; init; } = 24;

    /// <summary>
    /// Monthly rebalancing fee budget in basis points of month-start equity (e.g. 6 = 0.06% per month).
    /// </summary>
    public decimal MonthlyFeeBudgetBps { get; init; } = 6.0m;

    /// <summary>
    /// Hard upper risk exposure limit on BTC weight. Breaching this overrides the monthly fee budget to de-risk.
    /// </summary>
    public decimal MaxBtcWeight { get; init; } = 0.60m;

    /// <summary>
    /// Minimum notional order size in quote currency to avoid dust trades.
    /// </summary>
    public decimal MinOrderNotional { get; init; } = 250m;

    /// <summary>
    /// Cash reserve buffer fraction to prevent market-order rejections from price/fee rounding.
    /// </summary>
    public decimal CashReserveFraction { get; init; } = 0.005m;
}

/// <summary>
/// FeeGuard: Transaction-cost-budgeted dynamic portfolio rebalancer for unleveraged BTC/USDT spot.
/// Supports four controlled experiment modes (BuyAndHold, DailyFixed, FixedBand, FeeGuard) using
/// identical accounting, execution, and fixed-point decimal arithmetic.
/// </summary>
public sealed class FeeGuardRebalancer : Strategy<FeeGuardConfig>
{
    private readonly AverageTrueRange _atr;
    private Instrument? _instrument;

    private bool _initializedPortfolio;
    private ClientOrderId? _initialOrderId;

    private int _currentYear = -1;
    private int _currentMonth = -1;
    private DateOnly _lastDailyRebalanceDate = DateOnly.MinValue;

    private decimal _initialEquity;
    private decimal _peakEquity;
    private decimal _maxDrawdownPct;
    private decimal _lastPrice;

    private decimal _monthlyFeeBudget;
    private decimal _monthlyRebalanceFees;
    private decimal _totalFeesPaid;
    private decimal _rebalanceFeesPaid;
    private decimal _observedFeeRate;

    private decimal _driftSum;
    private decimal _maxAbsDrift;
    private int _driftSamples;

    private int _rebalanceOrders;
    private int _budgetBlockedCount;
    private int _emergencyOverrideCount;

    public FeeGuardRebalancer(FeeGuardConfig config)
        : base(config)
    {
        _atr = new AverageTrueRange(config.AtrPeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        Account? account = Portfolio.Account(_instrument.Id.Venue);
        if (account is null)
        {
            return;
        }

        decimal price = bar.Close.Value;
        if (price <= 0m)
        {
            return;
        }

        _lastPrice = price;

        decimal totalBtc = account.BalanceTotal(_instrument.BaseCurrency)?.Amount ?? 0m;
        decimal totalUsdt = account.BalanceTotal(_instrument.QuoteCurrency)?.Amount ?? 0m;
        decimal freeBtc = account.BalanceFree(_instrument.BaseCurrency)?.Amount ?? 0m;
        decimal freeUsdt = account.BalanceFree(_instrument.QuoteCurrency)?.Amount ?? 0m;

        decimal btcValue = totalBtc * price;
        decimal equity = totalUsdt + btcValue;
        if (equity <= 0m)
        {
            return;
        }

        DateTimeOffset barTime = bar.EventTime.ToDateTimeOffset();
        decimal takerFee = _observedFeeRate > 0m
            ? _observedFeeRate
            : (_instrument.TakerFee > 0m ? _instrument.TakerFee : 0.001m);

        // Track monthly fee budget reset at UTC month boundary.
        if (barTime.Year != _currentYear || barTime.Month != _currentMonth)
        {
            _currentYear = barTime.Year;
            _currentMonth = barTime.Month;
            _monthlyRebalanceFees = 0m;
            _monthlyFeeBudget = equity * Config.MonthlyFeeBudgetBps / 10_000m;
        }

        // Skip while an order is still working.
        if (Cache.OrdersOpen(_instrument.Id.Venue).Count > 0)
        {
            return;
        }

        // Step 1: Establish initial 50:50 portfolio on the first bar for all four experiment modes.
        if (!_initializedPortfolio)
        {
            _initialEquity = equity;
            _peakEquity = equity;
            _initializedPortfolio = true;
            _lastDailyRebalanceDate = DateOnly.FromDateTime(barTime.UtcDateTime);

            decimal initialBtcWeight = btcValue / equity;
            if (Math.Abs(initialBtcWeight - Config.TargetBtcWeight) > 0.005m)
            {
                SubmitRebalanceOrder(
                    targetWeight: Config.TargetBtcWeight,
                    equity: equity,
                    btcValue: btcValue,
                    freeBtc: freeBtc,
                    freeUsdt: freeUsdt,
                    price: price,
                    takerFee: takerFee,
                    isInitialAllocation: true);
            }

            return;
        }

        // Step 2: Update portfolio telemetry (mark-to-market total equity, drawdown, allocation drift).
        if (equity > _peakEquity)
        {
            _peakEquity = equity;
        }

        if (_peakEquity > 0m)
        {
            decimal dd = (_peakEquity - equity) / _peakEquity;
            if (dd > _maxDrawdownPct)
            {
                _maxDrawdownPct = dd;
            }
        }

        decimal btcWeight = btcValue / equity;
        decimal absDrift = Math.Abs(btcWeight - Config.TargetBtcWeight);
        _driftSum += absDrift;
        _driftSamples++;
        if (absDrift > _maxAbsDrift)
        {
            _maxAbsDrift = absDrift;
        }

        // Step 3: Dispatch by experiment mode.
        string mode = Config.Mode.Trim();
        if (string.Equals(mode, "BuyAndHold", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (string.Equals(mode, "DailyFixed", StringComparison.OrdinalIgnoreCase))
        {
            DateOnly today = DateOnly.FromDateTime(barTime.UtcDateTime);
            if (today != _lastDailyRebalanceDate)
            {
                _lastDailyRebalanceDate = today;
                SubmitRebalanceOrder(Config.TargetBtcWeight, equity, btcValue, freeBtc, freeUsdt, price, takerFee, isInitialAllocation: false);
            }

            return;
        }

        if (string.Equals(mode, "FixedBand", StringComparison.OrdinalIgnoreCase))
        {
            if (absDrift > Config.FixedBandWidth)
            {
                SubmitRebalanceOrder(Config.TargetBtcWeight, equity, btcValue, freeBtc, freeUsdt, price, takerFee, isInitialAllocation: false);
            }

            return;
        }

        // Default: FeeGuard dynamic cost-budgeted rebalancer.
        decimal relVol = _atr.IsInitialized ? _atr.Value / price : 0m;
        decimal rawBand = Config.BaseBandWidth + (Config.FeeMultiplier * takerFee) + (Config.VolMultiplier * relVol);
        decimal band = Math.Clamp(rawBand, Config.MinBandWidth, Config.MaxBandWidth);

        // Priority 1: Emergency risk override when BTC exposure exceeds hard ceiling.
        if (btcWeight > Config.MaxBtcWeight)
        {
            decimal emergencyTarget = Config.TargetBtcWeight;
            if (SubmitRebalanceOrder(emergencyTarget, equity, btcValue, freeBtc, freeUsdt, price, takerFee, isInitialAllocation: false))
            {
                _emergencyOverrideCount++;
            }

            return;
        }

        // Priority 2: Standard dynamic no-trade band with partial edge rebalance and monthly fee budget.
        if (absDrift <= band)
        {
            return;
        }

        decimal edgeOffset = band * Math.Clamp(Config.RebalanceTargetFraction, 0m, 0.95m);
        decimal targetWeight = btcWeight > Config.TargetBtcWeight
            ? Config.TargetBtcWeight + edgeOffset
            : Config.TargetBtcWeight - edgeOffset;

        decimal desiredNotionalDelta = Math.Abs((targetWeight * equity) - btcValue);
        if (desiredNotionalDelta < Config.MinOrderNotional)
        {
            return;
        }

        decimal estimatedFee = desiredNotionalDelta * takerFee;
        if (_monthlyRebalanceFees + estimatedFee > _monthlyFeeBudget)
        {
            _budgetBlockedCount++;
            return;
        }

        SubmitRebalanceOrder(targetWeight, equity, btcValue, freeBtc, freeUsdt, price, takerFee, isInitialAllocation: false);
    }

    private bool SubmitRebalanceOrder(
        decimal targetWeight,
        decimal equity,
        decimal btcValue,
        decimal freeBtc,
        decimal freeUsdt,
        decimal price,
        decimal takerFee,
        bool isInitialAllocation)
    {
        if (_instrument is null)
        {
            return false;
        }

        decimal targetBtcValue = targetWeight * equity;
        decimal deltaValue = targetBtcValue - btcValue;
        decimal absDelta = Math.Abs(deltaValue);
        if (absDelta < Config.MinOrderNotional)
        {
            return false;
        }

        OrderSide side = deltaValue > 0m ? OrderSide.Buy : OrderSide.Sell;
        decimal rawQty;
        if (side == OrderSide.Buy)
        {
            decimal usableCash = freeUsdt * (1m - Config.CashReserveFraction);
            decimal maxBuyValue = usableCash / (1m + takerFee);
            decimal buyValue = Math.Min(absDelta, maxBuyValue);
            if (buyValue < Config.MinOrderNotional)
            {
                return false;
            }

            rawQty = buyValue / price;
        }
        else
        {
            decimal desiredSellQty = absDelta / price;
            rawQty = Math.Min(desiredSellQty, freeBtc);
            if (rawQty * price < Config.MinOrderNotional)
            {
                return false;
            }
        }

        decimal step = _instrument.SizeIncrement.Value;
        decimal flooredQty = step > 0m ? Math.Floor(rawQty / step) * step : rawQty;
        decimal minQty = _instrument.MinQuantity?.Value ?? step;
        if (flooredQty < minQty || flooredQty <= 0m)
        {
            return false;
        }

        var order = OrderFactory.Market(Config.MarketKey, side, _instrument.MakeQuantity(flooredQty));
        if (isInitialAllocation)
        {
            _initialOrderId = order.ClientOrderId;
        }
        else
        {
            _rebalanceOrders++;
        }

        SubmitOrder(order);
        return true;
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        decimal fee = e.Commission.Amount;
        _totalFeesPaid += fee;
        decimal notional = e.LastQty.Value * e.LastPx.Value;
        if (notional > 0m && fee > 0m)
        {
            _observedFeeRate = fee / notional;
        }

        if (_initialOrderId is null || e.ClientOrderId != _initialOrderId)
        {
            _rebalanceFeesPaid += fee;
            _monthlyRebalanceFees += fee;
        }
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);

        Account? account = Portfolio.Account(_instrument.Id.Venue);
        decimal finalBtc = account?.BalanceTotal(_instrument.BaseCurrency)?.Amount ?? 0m;
        decimal finalUsdt = account?.BalanceTotal(_instrument.QuoteCurrency)?.Amount ?? 0m;
        decimal finalEquity = finalUsdt + (finalBtc * _lastPrice);
        decimal netReturnPct = _initialEquity > 0m ? ((finalEquity - _initialEquity) / _initialEquity) * 100m : 0m;
        decimal meanAbsDriftPct = _driftSamples > 0 ? (_driftSum / _driftSamples) * 100m : 0m;
        decimal maxAbsDriftPct = _maxAbsDrift * 100m;
        decimal maxDdPct = _maxDrawdownPct * 100m;

        string summary = string.Create(
            CultureInfo.InvariantCulture,
            $"[FeeGuardSummary] mode={Config.Mode} initialEquity={_initialEquity:F2} finalEquity={finalEquity:F2} netReturnPct={netReturnPct:F4} maxDrawdownPct={maxDdPct:F4} finalUsdt={finalUsdt:F2} finalBtc={finalBtc:F6} lastPrice={_lastPrice:F2} totalFees={_totalFeesPaid:F4} rebalanceFees={_rebalanceFeesPaid:F4} rebalanceOrders={_rebalanceOrders} meanAbsDriftPct={meanAbsDriftPct:F4} maxAbsDriftPct={maxAbsDriftPct:F4} budgetBlocked={_budgetBlockedCount} emergencyOverrides={_emergencyOverrideCount}");

        Log.LogInformation("{Summary}", summary);
    }
}
