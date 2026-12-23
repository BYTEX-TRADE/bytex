using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;
using static Slx202.Gate.GateAdaptiveMakerConfig;

namespace Slx202.Gate;

/// <summary>Fade a one-sided rejection of the first six UTC hours, at most once per day.</summary>
public sealed class GateAdaptiveMakerStrategy : Strategy<GateAdaptiveMakerConfig>, INeedsOrderSchedules
{
    private Snapshot _state = new();
    private Instrument _instrument = null!;

    private sealed class Snapshot
    {
        public UnixNanos LastBar { get; set; }
        public UnixNanos LastFunding { get; set; }
        public decimal Funding { get; set; }
        public decimal High { get; set; }
        public decimal Low { get; set; }
        public int OpeningBars { get; set; }
        public bool Entered { get; set; }
        public bool Exiting { get; set; }
        public ClientOrderId? Pending { get; set; }
        public int OrderCount { get; set; }
    }

    public GateAdaptiveMakerStrategy(GateAdaptiveMakerConfig config) : base(config)
    {
        if (config.RiskBudgetUsdt <= 0 || config.NotionalCapUsdt <= 0 || config.UseHyphensInClientOrderIds)
        {
            throw new ArgumentException("Use positive risk and notional budgets and compact client ids.");
        }
    }

    public IEnumerable<OrderSchedule> RequiredOrderSchedules() => [new AdaptiveMakerSchedule(new())];

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Market) ?? throw new InvalidOperationException($"Missing {Market}.");
        SubscribeBars(Series);
        SubscribeFundingRates(Market);
    }

    protected override void OnStop()
    {
        UnsubscribeBars(Series);
        UnsubscribeFundingRates(Market);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _state = new();
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        if (update.EventTime > _state.LastFunding)
        {
            _state.LastFunding = update.EventTime;
            _state.Funding = update.Rate;
        }
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.IsRevision || bar.EventTime <= _state.LastBar)
        {
            return;
        }

        if (bar.EventTime - _state.LastBar > TimeSpan.FromHours(1))
        {
            _state.OpeningBars = 0;
        }

        _state.LastBar = bar.EventTime;
        int hour = bar.EventTime.ToDateTimeUtc().Hour;
        if (hour == 1)
        {
            _state.High = bar.High.Value;
            _state.Low = bar.Low.Value;
            _state.OpeningBars = 1;
            _state.Entered = false;
        }
        else if (hour is >= 2 and <= 6 && _state.OpeningBars == hour - 1)
        {
            _state.High = Math.Max(_state.High, bar.High.Value);
            _state.Low = Math.Min(_state.Low, bar.Low.Value);
            _state.OpeningBars++;
        }

        if (StillWorking())
        {
            return;
        }

        decimal close = bar.Close.Value;
        decimal width = _state.High - _state.Low;
        decimal middle = (_state.High + _state.Low) / 2;
        decimal position = Cache.PositionsOpen(marketKey: Market, strategyId: StrategyId).Sum(p => p.SignedQuantity);
        if (position != 0)
        {
            bool reachedMidpoint = position > 0 ? close >= middle : close <= middle;
            bool invalidated = position > 0 ? close <= _state.Low - width / 2 : close >= _state.High + width / 2;
            if (_state.Exiting || reachedMidpoint || invalidated || hour is >= 20 or <= 6)
            {
                _state.Exiting = true;
                Route(position > 0 ? OrderSide.Sell : OrderSide.Buy, Math.Abs(position), reduceOnly: true);
            }
            return;
        }

        _state.Exiting = false;
        if (_state.Entered || _state.OpeningBars != 6 || hour is < 7 or > 12 || width <= 0 ||
            _state.LastFunding == UnixNanos.Zero || bar.EventTime - _state.LastFunding > TimeSpan.FromHours(9))
        {
            return;
        }

        bool brokeLow = bar.Low.Value < _state.Low;
        bool brokeHigh = bar.High.Value > _state.High;
        if (brokeLow == brokeHigh || close <= _state.Low || close >= _state.High ||
            (brokeLow ? close >= middle : close <= middle))
        {
            return;
        }

        // Only a previously published settlement may veto an expensive direction.
        if ((brokeLow ? _state.Funding : -_state.Funding) > 0.0001m)
        {
            return;
        }

        decimal distance = width / 2 + (brokeLow ? close - _state.Low : _state.High - close);
        decimal size = Math.Min(Config.RiskBudgetUsdt / distance, Config.NotionalCapUsdt / close);
        _state.Entered = true;
        Route(brokeLow ? OrderSide.Buy : OrderSide.Sell, size, reduceOnly: false);
    }

    private bool StillWorking()
    {
        if (_state.Pending is not { } id)
        {
            return false;
        }

        Order parent = Cache.Order(id) ?? throw new InvalidOperationException($"Missing parent {id}.");
        var children = Cache.OrdersForExecSpawn(id);
        if (children.Any(o => !o.IsClosed) || (!parent.IsClosed && children.Sum(o => o.FilledQuantity.Value) < parent.Quantity.Value))
        {
            return true;
        }

        _state.Pending = null;
        _state.Exiting |= parent.IsClosed;
        return false;
    }

    private void Route(OrderSide side, decimal size, bool reduceOnly)
    {
        Quantity qty = _instrument.MakeQuantity(size);
        if (qty.Value < (_instrument.MinQuantity ?? _instrument.SizeIncrement).Value)
        {
            return;
        }

        Order parent = OrderFactory.Market(Market, side, qty, reduceOnly: reduceOnly,
            orderScheduleId: AdaptiveMakerScheduleConfig.ScheduleId);
        _state.Pending = parent.ClientOrderId;
        _state.OrderCount = OrderFactory.OrderIdCount;
        SubmitOrder(parent);
    }

    protected override IDictionary<string, byte[]> OnSave() => new Dictionary<string, byte[]>
    {
        ["range.v1"] = JsonSerializer.SerializeToUtf8Bytes(_state, BytexJson.Options),
    };

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        _state = JsonSerializer.Deserialize<Snapshot>(state["range.v1"], BytexJson.Strict) ?? throw new JsonException("Missing range state.");
        // Strategy.Register counts cached children too, but only parent orders consume this sequence.
        OrderFactory.SetOrderIdCount(_state.OrderCount);
    }
}
