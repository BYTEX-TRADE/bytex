using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Astrorehan.EthBtcPairsSpread;

public sealed class PairsSpread : Strategy<PairsSpreadConfig>
{
    private static readonly CandleSeries Eth = CandleSeries.Parse("bx-candle:v2/BYBIT/ETHUSDT-PERP/hour/4/last/provider");
    private static readonly CandleSeries Btc = CandleSeries.Parse("bx-candle:v2/BYBIT/BTCUSDT-PERP/hour/4/last/provider");

    private Instrument _eth = null!;
    private Instrument _btc = null!;
    private SpreadWindow _window = null!;
    private Bar? _pending;
    private UnixNanos? _lastPair;
    private bool _armed;
    private bool _entryFailed;
    private int _held;

    public PairsSpread(PairsSpreadConfig config)
        : base(config)
    {
        config.Validate();
    }

    protected override void OnStart()
    {
        _eth = Contract(Eth);
        _btc = Contract(Btc);
        _window = new SpreadWindow(Config.Lookback);
        _pending = null;
        _lastPair = null;
        _armed = true;
        _entryFailed = false;
        _held = 0;
        SubscribeBars(Eth);
        SubscribeBars(Btc);
    }

    private Instrument Contract(CandleSeries series) =>
        Cache.Instrument(series.MarketKey) is CryptoPerpetual { IsInverse: false } contract
            ? contract
            : throw new InvalidOperationException($"Missing linear perpetual {series.MarketKey}.");

    protected override void OnBar(Bar bar)
    {
        if (bar.IsRevision || bar.EventTime <= _lastPair || (bar.CandleSeries != Eth && bar.CandleSeries != Btc))
        {
            return;
        }

        // Only one unmatched close is needed in a time-ordered replay. Either leg can arrive first.
        if (_pending is not { } other || bar.EventTime > other.EventTime)
        {
            _pending = bar;
            return;
        }

        if (bar.EventTime != other.EventTime || bar.CandleSeries == other.CandleSeries)
        {
            return;
        }

        _pending = null;
        UnixNanos? previous = _lastPair;
        _lastPair = bar.EventTime;
        if (bar.EventTime >= Config.FlattenAt)
        {
            Flatten();
            return;
        }

        if (previous is { } last && bar.EventTime != last.AddNanos(Eth.Spec.IntervalNanos))
        {
            // A return over a gap is not a four-hour return. Flatten and require a fresh window.
            Flatten();
            _window = new SpreadWindow(Config.Lookback);
            _armed = true;
        }

        Price eth = bar.CandleSeries == Eth ? bar.Close : other.Close;
        Price btc = bar.CandleSeries == Btc ? bar.Close : other.Close;
        if (_window.Update(eth.Value, btc.Value) is not { } signal)
        {
            return;
        }

        decimal distance = Math.Abs(signal.Z);
        bool crossed = _armed && distance >= Config.EntryZ;
        _armed = distance < Config.EntryZ;

        int legs = Cache.PositionsOpenCount(strategyId: StrategyId);
        if (legs > 0)
        {
            _held++;
            if (legs != 2 || distance <= Config.ExitZ || distance >= Config.StopZ || _held >= Config.MaxHoldingBars)
            {
                Flatten();
            }

            return;
        }

        if (crossed && distance < Config.StopZ && signal.Correlation >= Config.MinCorrelation
            && Cache.OrdersInflight(strategyId: StrategyId).Count == 0 && Cache.OrdersOpen(strategyId: StrategyId).Count == 0)
        {
            Enter(eth, btc, signal.Z > 0m ? OrderSide.Sell : OrderSide.Buy);
        }
    }

    private void Enter(Price eth, Price btc, OrderSide ethSide)
    {
        // BTC has the coarser lot in USDT. Match ETH against the rounded BTC exposure.
        Quantity btcSize = _btc.MakeQuantity(Config.LegNotionalUsdt / (btc.Value * _btc.Multiplier.Value));
        decimal target = _btc.NotionalValue(btcSize, btc).Amount;
        Quantity ethSize = _eth.MakeQuantity(target / (eth.Value * _eth.Multiplier.Value));
        if (!Tradable(_btc, btcSize, btc) || !Tradable(_eth, ethSize, eth))
        {
            return;
        }

        _held = 0;
        _entryFailed = false;
        // One decision, two market routes. An OrderList uses the first instrument's matching engine.
        SubmitOrder(OrderFactory.Market(Eth.MarketKey, ethSide, ethSize, TimeInForce.Fok));
        if (!_entryFailed)
        {
            SubmitOrder(OrderFactory.Market(Btc.MarketKey, ethSide.Opposite(), btcSize, TimeInForce.Fok));
        }
    }

    private static bool Tradable(Instrument instrument, Quantity quantity, Price price) =>
        quantity.IsPositive && quantity.Value >= (instrument.MinQuantity?.Value ?? 0m)
        && quantity.Value <= (instrument.MaxQuantity?.Value ?? decimal.MaxValue)
        && instrument.NotionalValue(quantity, price).Amount >= (instrument.MinNotional?.Amount ?? 0m);

    protected override void OnOrderEvent(OrderEvent e)
    {
        if (Cache.Order(e.ClientOrderId) is not { IsReduceOnly: false })
        {
            return;
        }

        // FOK protects each leg separately. Unwind the other leg even if its fill arrives later.
        if (e is OrderDenied or OrderRejected or OrderCanceled or OrderExpired)
        {
            _entryFailed = true;
            Flatten();
        }
        else if (_entryFailed && e is OrderFilled)
        {
            CloseAllPositions(e.MarketKey);
        }
    }

    private void Flatten()
    {
        CancelAllOrdersAllInstruments();
        CloseAllPositions(Eth.MarketKey);
        CloseAllPositions(Btc.MarketKey);
    }

    protected override void OnStop()
    {
        Flatten();
        UnsubscribeBars(Eth);
        UnsubscribeBars(Btc);
    }
}
