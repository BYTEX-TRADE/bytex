using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.IFP;

public sealed record IfpStrategyConfig : StrategyConfig
{
    public IfpStrategyConfig() => ManageContingentOrders = true;

    public required MarketKey MarketKey { get; init; }
    public required CandleSeries CandleSeries { get; init; }
    public decimal RiskFraction { get; init; } = 0.01m;
    public decimal AtrBufferMultiple { get; init; } = 0.5m;
    public decimal RewardRiskMultiple { get; init; } = 2m;
}

/// <summary>Runs IFP over final H1 bars and submits Bytex bracket lists for qualified signals.</summary>
public sealed class IfpStrategy : Strategy<IfpStrategyConfig>
{
    private readonly Ichimoku _ichimoku = new(9, 26, 52);
    private readonly RelativeStrengthIndex _rsi = new(14);
    private readonly AverageTrueRange _atr = new(14);
    private readonly ConfirmedFractalDetector _fractals = new();
    private readonly FibonacciImpulseTracker _impulses = new();
    private readonly List<ConfirmedFractal> _confirmedSwings = [];
    private readonly HashSet<ClientOrderId> _activeBracketOrderIds = [];
    private Instrument? _instrument;
    private Bar? _previousBar;
    private UnixNanos? _lastCompletedBarTime;
    private ClientOrderId? _entryOrderId;

    public IfpStrategy(IfpStrategyConfig config) : base(config)
    {
    }

    public IfpSignalResult? LastSignal { get; private set; }

    public int CompletedBarsProcessed => _fractals.Count;

    public int EntryOrdersSubmitted { get; private set; }

    public string? LastEntrySkipReason { get; private set; }

    protected override void OnStart()
    {
        if (Config.MarketKey != Config.CandleSeries.MarketKey || Config.CandleSeries.Spec.Aggregation != SamplingMethod.Hour ||
            Config.CandleSeries.Spec.Step != 1 || Config.CandleSeries.Spec.PriceType != PriceType.Last ||
            Config.RiskFraction <= 0m || Config.AtrBufferMultiple <= 0m || Config.RewardRiskMultiple <= 0m)
        {
            Log.LogError("IFP requires a valid BTCUSDT H1 Last-price candle series and positive risk parameters");
            Stop();
            return;
        }

        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null || !_instrument.Id.Symbol.Value.Contains("BTCUSDT", StringComparison.OrdinalIgnoreCase) ||
            _instrument.AssetClass != AssetClass.Crypto || _instrument.InstrumentClass != InstrumentClass.Swap || _instrument.IsInverse ||
            _instrument.QuoteCurrency != Currencies.USDT || _instrument.SettlementCurrency != Currencies.USDT)
        {
            Log.LogError("IFP market {MarketKey} is not a Bytex BTCUSDT linear USDT-settled perpetual", Config.MarketKey);
            Stop();
            return;
        }

        // Do not register these indicators with RuntimeModule: its automatic bar dispatch includes revision bars.
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || bar.CandleSeries != Config.CandleSeries || bar.IsRevision ||
            (_lastCompletedBarTime is { } last && bar.EventTime <= last))
        {
            return;
        }

        _ichimoku.Update(bar);
        _rsi.Update(bar);
        _atr.Update(bar);
        int candleIndex = _fractals.Count;
        foreach (ConfirmedFractal swing in _fractals.Add(bar))
        {
            _confirmedSwings.Add(swing);
            _impulses.Add(swing);
        }

        IfpSignalInput snapshot = new(
            bar,
            _previousBar,
            candleIndex,
            _ichimoku.IsInitialized,
            _ichimoku.IsInitialized ? _ichimoku.CloudTop : null,
            _ichimoku.IsInitialized ? _ichimoku.CloudBottom : null,
            _rsi.IsInitialized,
            _rsi.IsInitialized ? _rsi.Value : null,
            _impulses.Current,
            _confirmedSwings);
        LastSignal = IfpSignalEvaluator.Evaluate(snapshot);
        _lastCompletedBarTime = bar.EventTime;
        _previousBar = bar;

        if (LastSignal.Signal is not (IfpSignal.Long or IfpSignal.Short))
        {
            return;
        }

        if (!_atr.IsInitialized)
        {
            LastEntrySkipReason = "ATR warming up";
            return;
        }
        if (HasExposureOrOrders())
        {
            LastEntrySkipReason = "Market already has a position or working order";
            return;
        }

        SubmitProtectedEntry(LastSignal.Signal, bar.Close);
    }

    private bool HasExposureOrOrders() => _entryOrderId is not null || !Portfolio.IsFlat(Config.MarketKey) ||
        Cache.OrdersOpen(marketKey: Config.MarketKey).Count > 0;

    private void SubmitProtectedEntry(IfpSignal signal, Price entry)
    {
        if (_instrument is null)
        {
            LastEntrySkipReason = "Instrument unavailable";
            return;
        }
        if (_impulses.Current is not { } impulse)
        {
            LastEntrySkipReason = "Impulse unavailable";
            return;
        }
        if (!_atr.IsInitialized)
        {
            LastEntrySkipReason = "ATR warming up";
            return;
        }
        if (!TryGetEquity(out Money balance, out Money unrealized, out string equityFailure))
        {
            LastEntrySkipReason = equityFailure;
            return;
        }

        bool isLong = signal == IfpSignal.Long;
        ConfirmedFractal? structure = _confirmedSwings.LastOrDefault(s =>
            s.Kind == (isLong ? FractalKind.Low : FractalKind.High) &&
            s.CandleIndex >= impulse.Origin.CandleIndex && s.CandleIndex < _fractals.Count);
        decimal structurePrice = structure is { Price: > 0m } swing ? swing.Price : impulse.Origin.Price;
        decimal buffer = _atr.Value * Config.AtrBufferMultiple;
        Price stop = _instrument.MakePrice(isLong ? structurePrice - buffer : structurePrice + buffer);
        decimal distance = Math.Abs(entry.Value - stop.Value);
        if (stop.Value <= 0m || distance <= 0m)
        {
            LastEntrySkipReason = "Invalid protective stop";
            return;
        }

        Quantity? sized = RiskSizer.Calculate(_instrument, balance, unrealized, entry, stop, isLong, Config.RiskFraction, _instrument.TakerFee);
        if (sized is not { Value: > 0m } quantity)
        {
            LastEntrySkipReason = "RiskSizer rejected quantity";
            return;
        }

        Price target = _instrument.MakePrice(isLong
            ? entry.Value + distance * Config.RewardRiskMultiple
            : entry.Value - distance * Config.RewardRiskMultiple);
        if ((isLong && target.Value <= entry.Value) || (!isLong && target.Value >= entry.Value))
        {
            LastEntrySkipReason = "Invalid take-profit price";
            return;
        }

        OrderList bracket = OrderFactory.BracketOrder(
            Config.MarketKey,
            isLong ? OrderSide.Buy : OrderSide.Sell,
            quantity,
            stop,
            target,
            takeProfitPostOnly: false);
        _entryOrderId = bracket.First.ClientOrderId;
        foreach (Order order in bracket.Orders)
        {
            _activeBracketOrderIds.Add(order.ClientOrderId);
        }
        LastEntrySkipReason = null;
        EntryOrdersSubmitted++;
        SubmitOrderList(bracket);
    }

    private bool TryGetEquity(out Money balance, out Money unrealized, out string failure)
    {
        balance = Money.Zero(Currencies.USDT);
        unrealized = Money.Zero(Currencies.USDT);
        failure = "USDT account balance unavailable";
        if (_instrument is null)
        {
            failure = "Instrument unavailable while calculating account equity";
            return false;
        }
        if (Portfolio.Account(_instrument.Venue) is not { } account)
        {
            failure = "Bytex account unavailable for instrument venue";
            return false;
        }
        if (account.BalanceTotal(Currencies.USDT) is not { } accountBalance)
        {
            return false;
        }

        balance = accountBalance;

        IReadOnlyDictionary<Currency, Money> unrealizedByCurrency = Portfolio.UnrealizedPnls(_instrument.Venue);
        if (unrealizedByCurrency.TryGetValue(Currencies.USDT, out Money pnl))
        {
            unrealized = pnl;
        }

        Money equity = balance + unrealized;
        if (equity.Amount <= 0m)
        {
            failure = "Calculated USDT equity is not positive";
            return false;
        }
        failure = string.Empty;
        return true;
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (!_activeBracketOrderIds.Contains(e.ClientOrderId))
        {
            return;
        }
        if (_entryOrderId == e.ClientOrderId && Cache.Order(e.ClientOrderId) is { IsClosed: true })
        {
            _entryOrderId = null;
        }
        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            return;
        }
        _entryOrderId = null;
        _activeBracketOrderIds.Clear();
    }

    protected override void OnOrderRejected(OrderRejected e) => HandleBracketOrderTerminal(e.ClientOrderId);

    protected override void OnOrderDenied(OrderDenied e) => HandleBracketOrderTerminal(e.ClientOrderId);

    protected override void OnOrderCanceled(OrderCanceled e) => HandleBracketOrderTerminal(e.ClientOrderId);

    protected override void OnOrderExpired(OrderExpired e) => HandleBracketOrderTerminal(e.ClientOrderId);

    private void HandleBracketOrderTerminal(ClientOrderId id)
    {
        if (!_activeBracketOrderIds.Contains(id))
        {
            return;
        }

        if (_entryOrderId == id)
        {
            _entryOrderId = null;
            if (Cache.Order(id) is { } entryOrder)
            {
                foreach (ClientOrderId linkedId in entryOrder.LinkedOrderIds)
                {
                    if (Cache.Order(linkedId) is { IsClosed: false } linked)
                    {
                        CancelOrder(linked);
                    }
                }
            }
        }
        _activeBracketOrderIds.Remove(id);
        if (Portfolio.IsFlat(Config.MarketKey))
        {
            return;
        }

        if (_entryOrderId is null)
        {
            // A terminal entry with partial fills, or a terminal protective child, can leave exposure without both exits.
            // Close it rather than leave the market position unprotected.
            CloseAllPositions(Config.MarketKey);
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
}
