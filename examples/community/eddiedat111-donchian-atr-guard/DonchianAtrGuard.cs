using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Eddiedat111.DonchianAtrGuard;

public sealed record DonchianAtrGuardConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Bars in the breakout channel, measured before the current bar.</summary>
    public int EntryPeriod { get; init; } = 20;

    /// <summary>Bars in the exit channel, measured before the current bar.</summary>
    public int ExitPeriod { get; init; } = 10;

    public int AtrPeriod { get; init; } = 14;

    /// <summary>Stop distance below the signal close, in ATRs.</summary>
    public decimal StopAtrMultiple { get; init; } = 2m;

    /// <summary>Quote-currency equity the run starts with; realized PnL is added to it.</summary>
    public decimal StartingEquity { get; init; } = 100_000m;

    /// <summary>Fraction of equity risked between the signal close and the stop.</summary>
    public decimal RiskFraction { get; init; } = 0.01m;

    /// <summary>Hard ceiling on one position, as a fraction of equity.</summary>
    public decimal MaxNotionalFraction { get; init; } = 0.50m;

    /// <summary>Realized drawdown from starting equity that halts the strategy for the run.</summary>
    public decimal KillSwitchDrawdownFraction { get; init; } = 0.15m;
}

/// <summary>
/// Long-only Donchian breakout with the risk rules stated up front rather than
/// implied by a fixed trade size.
///
/// Entry: the close breaks above the highest high of the previous
/// <see cref="DonchianAtrGuardConfig.EntryPeriod"/> bars. Exit: the close
/// falls below the lowest low of the previous
/// <see cref="DonchianAtrGuardConfig.ExitPeriod"/> bars, or reaches a stop
/// placed a fixed number of ATRs under the signal close. Both channels exclude
/// the current bar, so a breakout is measured against bars that had already
/// closed when the signal bar arrived.
///
/// Size comes from the stop distance: risk fraction times equity, divided by
/// the ATR stop distance, then capped at a maximum fraction of equity in
/// notional. A realized-drawdown kill switch closes any position and refuses
/// every later entry. Each decision is logged as one RISK_AUDIT line carrying
/// the numbers it was made from, so a reviewer can check the guard from the
/// log alone.
/// </summary>
public sealed class DonchianAtrGuard : Strategy<DonchianAtrGuardConfig>
{
    private readonly DonchianChannel _entry;
    private readonly DonchianChannel _exit;
    private readonly AverageTrueRange _atr;
    private Instrument? _instrument;
    private decimal? _stopPrice;
    private bool _awaitingFill;
    private bool _halted;

    public DonchianAtrGuard(DonchianAtrGuardConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.EntryPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.ExitPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.StopAtrMultiple, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.StartingEquity, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.RiskFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.RiskFraction, 1m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.MaxNotionalFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.MaxNotionalFraction, 1m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.KillSwitchDrawdownFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.KillSwitchDrawdownFraction, 1m);

        _entry = new DonchianChannel(config.EntryPeriod, excludeCurrent: true);
        _exit = new DonchianChannel(config.ExitPeriod, excludeCurrent: true);
        _atr = new AverageTrueRange(config.AtrPeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found; stopping", Config.MarketKey);
            Stop();
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _entry);
        RegisterIndicatorForBars(Config.CandleSeries, _exit);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || _awaitingFill)
        {
            return;
        }

        decimal equity = Config.StartingEquity + (Portfolio.RealizedPnl(Config.MarketKey)?.Amount ?? 0m);

        if (!_halted && equity <= Config.StartingEquity * (1m - Config.KillSwitchDrawdownFraction))
        {
            _halted = true;
            Log.LogWarning(
                "RISK_AUDIT kill-switch equity={Equity} starting={Starting} drawdownLimit={Limit}",
                equity, Config.StartingEquity, Config.KillSwitchDrawdownFraction);
            if (Portfolio.IsNetLong(Config.MarketKey))
            {
                _awaitingFill = true;
                CloseAllPositions(Config.MarketKey);
            }

            return;
        }

        if (_halted || !_entry.IsInitialized || !_exit.IsInitialized || !_atr.IsInitialized)
        {
            return;
        }

        decimal close = bar.Close.Value;

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            string? reason = _stopPrice is { } stop && close <= stop
                ? "atr-stop"
                : close < _exit.Lower
                    ? "donchian-exit"
                    : null;
            if (reason is not null)
            {
                Log.LogInformation(
                    "RISK_AUDIT exit reason={Reason} close={Close} stop={Stop} exitLower={ExitLower} equity={Equity}",
                    reason, close, _stopPrice, _exit.Lower, equity);
                _stopPrice = null;
                _awaitingFill = true;
                CloseAllPositions(Config.MarketKey);
            }

            return;
        }

        if (!Portfolio.IsFlat(Config.MarketKey) || close <= _entry.Upper || _atr.Value <= 0m)
        {
            return;
        }

        decimal stopDistance = Config.StopAtrMultiple * _atr.Value;
        decimal riskQuantity = equity * Config.RiskFraction / stopDistance;
        decimal capQuantity = equity * Config.MaxNotionalFraction / close;
        decimal quantity = Math.Min(riskQuantity, capQuantity);
        if (quantity <= 0m)
        {
            return;
        }

        _stopPrice = close - stopDistance;
        Log.LogInformation(
            "RISK_AUDIT entry close={Close} entryUpper={EntryUpper} atr={Atr} stop={Stop} equity={Equity} riskQuantity={RiskQuantity} capQuantity={CapQuantity} quantity={Quantity} capped={Capped}",
            close, _entry.Upper, _atr.Value, _stopPrice, equity, riskQuantity, capQuantity, quantity,
            capQuantity < riskQuantity);
        _awaitingFill = true;
        SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(quantity)));
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        _awaitingFill = false;
        Log.LogInformation(
            "RISK_AUDIT fill side={Side} quantity={Quantity} price={Price} commission={Commission}",
            e.OrderSide, e.LastQty, e.LastPx, e.Commission);
    }

    protected override void OnOrderDenied(OrderDenied e)
    {
        _awaitingFill = false;
        _stopPrice = Portfolio.IsFlat(Config.MarketKey) ? null : _stopPrice;
        Log.LogWarning("RISK_AUDIT order-denied reason={Reason}", e.Reason);
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        _awaitingFill = false;
        _stopPrice = Portfolio.IsFlat(Config.MarketKey) ? null : _stopPrice;
        Log.LogWarning("RISK_AUDIT order-rejected reason={Reason}", e.Reason);
    }

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }
}
