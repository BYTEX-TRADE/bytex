using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Timing;

namespace Bytex.Core.Engines;

/// <summary>
/// Accumulates prices and sizes into an open bar.
/// </summary>
public sealed class BarBuilder
{
    private readonly CandleSeries _candleSeries;
    private byte _pricePrecision;
    private byte _sizePrecision;

    internal void UpdatePrecision(byte pricePrecision, byte sizePrecision)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pricePrecision, Price.MaxPrecision);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sizePrecision, Quantity.MaxPrecision);
        _pricePrecision = pricePrecision;
        _sizePrecision = sizePrecision;
    }
    private decimal? _open;
    private decimal _high;
    private decimal _low;
    private decimal _close;
    private decimal _volume;
    private decimal _lastClose;

    internal bool HasLastClose { get; private set; }

    internal void DiscardWindow(bool retainClose)
    {
        if (retainClose && IsInitialized)
        {
            _lastClose = _close;
            HasLastClose = true;
        }
        else if (!retainClose)
        {
            HasLastClose = false;
            _lastClose = 0m;
        }

        Reset();
    }

    public BarBuilder(CandleSeries candleSeries, byte pricePrecision, byte sizePrecision)
    {
        _candleSeries = candleSeries;
        UpdatePrecision(pricePrecision, sizePrecision);
    }

    public bool IsInitialized => _open is not null;

    public int Count { get; private set; }

    public UnixNanos TsLast { get; private set; }

    public void Update(Price price, Quantity size, UnixNanos eventTime) => Update(price, size.Value, eventTime);

    internal void Update(Price price, decimal size, UnixNanos eventTime)
    {
        decimal p = price.Value;
        if (_open is null)
        {
            _open = p;
            _high = p;
            _low = p;
        }
        else
        {
            if (p > _high)
            {
                _high = p;
            }

            if (p < _low)
            {
                _low = p;
            }
        }

        _close = p;
        _volume += size;
        Count++;
        TsLast = eventTime;
    }

    public void UpdateBar(Bar bar) => UpdateBar(bar, bar.Volume.Value);

    internal void UpdateBar(Bar bar, decimal volume)
    {
        if (_open is null)
        {
            _open = bar.Open.Value;
            _high = bar.High.Value;
            _low = bar.Low.Value;
        }
        else
        {
            _high = Math.Max(_high, bar.High.Value);
            _low = Math.Min(_low, bar.Low.Value);
        }

        _close = bar.Close.Value;
        _volume += volume;
        Count++;
        TsLast = bar.EventTime;
    }

    public void Reset()
    {
        _open = null;
        _high = 0m;
        _low = 0m;
        _close = 0m;
        _volume = 0m;
        Count = 0;
    }

    private Price OutputPrice(decimal value)
    {
        byte precision = _pricePrecision;
        if (_candleSeries.Spec.PriceType == PriceType.Mid)
        {
            while (precision < Price.MaxPrecision && decimal.Round(value, precision) != value)
            {
                precision++;
            }
        }

        return new Price(value, precision);
    }

    public Bar Build(UnixNanos eventTime, UnixNanos createdTime)
    {
        decimal open = _open ?? _close;
        Bar bar = new(
            _candleSeries,
            OutputPrice(open),
            OutputPrice(_high),
            OutputPrice(_low),
            OutputPrice(_close),
            new Quantity(_volume, _sizePrecision),
            eventTime,
            createdTime);
        _lastClose = _close;
        HasLastClose = true;
        Reset();
        return bar;
    }

    /// <summary>Builds a bar using the last close as the open (for empty intervals).</summary>
    public Bar BuildFromLastClose(UnixNanos eventTime, UnixNanos createdTime)
    {
        if (_open is null)
        {
            if (!HasLastClose) { throw new InvalidOperationException("No prior close is available for an empty bar."); }
            _open = _lastClose;
            _high = _lastClose;
            _low = _lastClose;
            _close = _lastClose;
        }

        return Build(eventTime, createdTime);
    }
}

/// <summary>
/// Base for bar aggregators that turn ticks into bars according to a <see cref="SamplingRule"/>.
/// </summary>
public abstract class BarAggregator
{
    protected BarAggregator(Instrument instrument, CandleSeries candleSeries, Action<Bar> handler, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(clock);
        Instrument = instrument;
        CandleSeries = candleSeries;
        Handler = handler;
        Clock = clock;
        Builder = new BarBuilder(candleSeries, instrument.PricePrecision, instrument.SizePrecision);
    }

    public Instrument Instrument { get; private set; }

    internal void UpdateInstrument(Instrument instrument)
    {
        Instrument = instrument;
        Builder.UpdatePrecision(instrument.PricePrecision, instrument.SizePrecision);
    }

    internal decimal UnitValue(Price price) => price.Value == 0m ? 0m :
        Instrument.Multiplier.Value * (Instrument.IsInverse ? 1m / Math.Abs(price.Value) : Math.Abs(price.Value));

    public CandleSeries CandleSeries { get; }

    protected Action<Bar> Handler { get; }

    protected IClock Clock { get; }

    protected BarBuilder Builder { get; }

    internal void HandleMark(MarkPriceUpdate update) =>
        ApplyUpdate(update.Value, Quantity.Zero(Instrument.SizePrecision), update.EventTime);

    public void HandleQuoteTick(QuoteTick tick)
    {
        Price price = tick.ExtractPrice(CandleSeries.Spec.PriceType);
        Quantity size = tick.ExtractSize(CandleSeries.Spec.PriceType);
        ApplyUpdate(price, size, tick.EventTime);
    }

    /// <summary>
    /// Virtual because a bar that signs its updates needs the side the trade took the liquidity from, which only the
    /// trade carries (R2.12); every other aggregation needs a price and a size and nothing else.
    /// </summary>
    public virtual void HandleTradeTick(TradeTick tick) => ApplyUpdate(tick.Price, tick.Size, tick.EventTime);

    public virtual void HandleBar(Bar bar) => HandleBarCore(bar);

    internal virtual void HandleBarCore(Bar bar)
    {
        Builder.UpdateBar(bar);
        AfterUpdate(bar.EventTime);
    }

    protected abstract void ApplyUpdate(Price price, Quantity size, UnixNanos eventTime);

    internal void RequireRule(SamplingMethod method)
    {
        if (CandleSeries.Spec.Aggregation != method || CandleSeries.Spec.Step <= 0)
        {
            throw new ArgumentException($"Expected a positive {method} sampling rule.", nameof(CandleSeries));
        }
    }

    internal void Split(Price price, decimal size, UnixNanos time, Bar? source, decimal unit, ref decimal progress)
    {
        // Keep split portions as decimals until the complete bar is rounded by the builder.
        decimal remaining = size * unit;
        if (unit == 0m)
        {
            AddPortion(size);
            return;
        }

        while (remaining > 0m)
        {
            decimal take = Math.Min(CandleSeries.Spec.Step - progress, remaining);
            AddPortion(take / unit);
            progress += take;
            remaining -= take;
            if (progress >= CandleSeries.Spec.Step)
            {
                progress = 0m;
                Emit(time);
            }
        }

        void AddPortion(decimal portion)
        {
            if (source is { } bar)
            {
                Builder.UpdateBar(bar, portion);
            }
            else
            {
                Builder.Update(price, portion, time);
            }
        }
    }

    protected virtual void AfterUpdate(UnixNanos eventTime)
    {
    }

    protected void Emit(UnixNanos eventTime)
    {
        if (!Builder.IsInitialized)
        {
            return;
        }

        Bar bar = Builder.Build(eventTime, Clock.Timestamp);
        Handler(bar);
    }

    public virtual void Stop()
    {
        ClearProgress();
        Builder.DiscardWindow(retainClose: false);
    }

    internal virtual void ClearProgress() { }
}

public sealed class TickBarAggregator : BarAggregator
{
    public TickBarAggregator(Instrument instrument, CandleSeries candleSeries, Action<Bar> handler, IClock clock)
        : base(instrument, candleSeries, handler, clock)
    {
        RequireRule(SamplingMethod.Tick);
    }

    protected override void ApplyUpdate(Price price, Quantity size, UnixNanos eventTime)
    {
        Builder.Update(price, size, eventTime);
        EmitIfComplete(eventTime);
    }

    internal override void HandleBarCore(Bar bar)
    {
        Builder.UpdateBar(bar);
        EmitIfComplete(bar.EventTime);
    }

    private void EmitIfComplete(UnixNanos eventTime)
    {
        if (Builder.Count >= CandleSeries.Spec.Step)
        {
            Emit(eventTime);
        }
    }
}

public sealed class VolumeBarAggregator : BarAggregator
{
    private decimal _cumulative;

    internal override void ClearProgress() => _cumulative = 0m;

    public VolumeBarAggregator(Instrument instrument, CandleSeries candleSeries, Action<Bar> handler, IClock clock)
        : base(instrument, candleSeries, handler, clock)
    {
        RequireRule(SamplingMethod.Volume);
    }

    protected override void ApplyUpdate(Price price, Quantity size, UnixNanos eventTime) =>
        Split(price, size.Value, eventTime, null, 1m, ref _cumulative);

    internal override void HandleBarCore(Bar bar) =>
        Split(bar.Close, bar.Volume.Value, bar.EventTime, bar, 1m, ref _cumulative);
}

public sealed class ValueBarAggregator : BarAggregator
{
    private decimal _cumulative;

    internal override void ClearProgress() => _cumulative = 0m;

    public ValueBarAggregator(Instrument instrument, CandleSeries candleSeries, Action<Bar> handler, IClock clock)
        : base(instrument, candleSeries, handler, clock)
    {
        RequireRule(SamplingMethod.Value);
    }

    protected override void ApplyUpdate(Price price, Quantity size, UnixNanos eventTime) =>
        Split(price, size.Value, eventTime, null, UnitValue(price), ref _cumulative);

    internal override void HandleBarCore(Bar bar) =>
        Split(bar.Close, bar.Volume.Value, bar.EventTime, bar, UnitValue(bar.Close), ref _cumulative);
}

/// <summary>
/// Emits a bar at each interval boundary using the clock's timer. The bar's timestamp is the interval close.
/// </summary>
public sealed class TimeBarAggregator : BarAggregator
{
    private readonly string _timerName;
    private readonly long _intervalNanos;
    private readonly bool _buildWithNoUpdates;
    private readonly bool _timestampOnClose;
    private UnixNanos _nextClose;
    private long _generation;
    private bool _started;
    private long? _sourceInterval;
    private TimeEvent? _awaitingClose;
    private BarBuilder? _boundaryTicks;

    /// <summary>
    /// The first moment this aggregator was watching. A window that opened before it is a window this aggregator did
    /// not see the whole of, and the bar for it is never published.
    /// </summary>
    private UnixNanos _watchingFrom;

    /// <summary>Counted so that a run can say how many windows it declined to publish rather than only logging them.</summary>
    public int Incomplete { get; private set; }

    public TimeBarAggregator(Instrument instrument, CandleSeries candleSeries, Action<Bar> handler, IClock clock, bool buildWithNoUpdates = false, bool timestampOnClose = true)
        : base(instrument, candleSeries, handler, clock)
    {
        if (!candleSeries.Spec.IsTimeAggregated || candleSeries.Spec.Step <= 0)
        {
            throw new ArgumentException("TimeBarAggregator requires a time-based specification.", nameof(candleSeries));
        }

        _intervalNanos = candleSeries.Spec.IntervalNanos;
        _timerName = $"bar-{candleSeries}";
        _buildWithNoUpdates = buildWithNoUpdates;
        _timestampOnClose = timestampOnClose;
    }

    public void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        UnixNanos now = Clock.Timestamp;
        _watchingFrom = now;
        // The Unix epoch is Thursday. Anchor weeks to the Monday of the same UTC week.
        long shift = CandleSeries.Spec.Aggregation == SamplingMethod.Week ? 3L * UnixNanos.NanosPerDay : 0L;
        _nextClose = now.AddNanos(shift).FloorTo(_intervalNanos).AddNanos(_intervalNanos - shift);
        long generation = ++_generation;
        Clock.SetTimer(_timerName, TimeSpan.FromTicks(_intervalNanos / UnixNanos.NanosPerTick), _nextClose.AddNanos(-_intervalNanos), null,
            e => { if (_generation == generation) { OnTimer(e); } });
    }

    public override void Stop()
    {
        if (_started)
        {
            Clock.CancelTimer(_timerName);
            _started = false;
            _sourceInterval = null;
            _awaitingClose = null;
            _boundaryTicks = null;
            Builder.DiscardWindow(retainClose: false);
        }
    }

    protected override void ApplyUpdate(Price price, Quantity size, UnixNanos eventTime)
    {
        if (!_started)
        {
            Start();
        }

        // Each aggregation period has its own watermark. A late trade can still
        // belong to a wider open interval, even if the shorter one has closed.
        if (eventTime < _nextClose.AddNanos(-_intervalNanos)) { return; }
        if (_awaitingClose is { } close && close.EventTime <= eventTime)
        {
            // A tick in the next window says nothing about whether the provider
            // has finished the last bar. Accumulate it separately in bounded space.
            _boundaryTicks ??= new BarBuilder(CandleSeries, Instrument.PricePrecision, Instrument.SizePrecision);
            _boundaryTicks.Update(price, size, eventTime);
            return;
        }

        // A target window consumes one source only. Zero denotes the underlying tick feed.
        _sourceInterval ??= 0;
        if (_sourceInterval == 0)
        {
            Builder.Update(price, size, eventTime);
        }
    }

    public override void HandleBar(Bar bar)
    {
        if (!bar.CandleSeries.Spec.IsTimeAggregated) { return; }
        long interval = bar.CandleSeries.Spec.IntervalNanos;
        if (interval >= _intervalNanos || _intervalNanos % interval != 0) { return; }
        if (!_started)
        {
            Start();
        }

        if (_awaitingClose is not null && _sourceInterval != interval) { return; }
        FinishPendingWindow(bar.EventTime, bar.CreatedTime);
        // Provider bars are completed intervals. A repeated close carries the
        // original volume again, unlike two independent ticks at the same time.
        if (_sourceInterval == interval && Builder.IsInitialized && bar.EventTime <= Builder.TsLast) { return; }

        if (_awaitingClose is { } pending)
        {
            if (pending.EventTime == bar.EventTime && _sourceInterval == bar.CandleSeries.Spec.IntervalNanos)
            {
                base.HandleBar(bar);
                _awaitingClose = null;
                Finish(pending.EventTime, bar.CreatedTime > pending.CreatedTime ? bar.CreatedTime : pending.CreatedTime);
                ReplayBoundaryTicks();
            }

            return;
        }

        if (bar.EventTime <= _nextClose.AddNanos(-_intervalNanos))
        {
            return;
        }

        if (_sourceInterval is null && bar.EventTime == _watchingFrom)
        {
            // A closed provider bar proves coverage of its entire interval, including time before registration.
            _watchingFrom = bar.EventTime.AddNanos(-interval);
        }
        _sourceInterval ??= interval;
        if (_sourceInterval == bar.CandleSeries.Spec.IntervalNanos)
        {
            base.HandleBar(bar);
        }
    }

    private void ReplayBoundaryTicks()
    {
        if (_boundaryTicks is { } ticks)
        {
            _boundaryTicks = null;
            _sourceInterval = 0;
            Builder.UpdateBar(ticks.Build(ticks.TsLast, Clock.Timestamp));
        }
    }

    private void FinishPendingWindow(UnixNanos time, UnixNanos received)
    {
        if (_awaitingClose is { } pending && time > pending.EventTime)
        {
            _awaitingClose = null;
            // Sparse providers omit quiet intervals. Once time moves past the boundary,
            // close with the samples already received, before adding the next window.
            Finish(pending.EventTime, received > pending.CreatedTime ? received : pending.CreatedTime);
            ReplayBoundaryTicks();
        }
    }

    private void OnTimer(TimeEvent e)
    {
        if (!_started)
        {
            return;
        }

        FinishPendingWindow(e.EventTime, e.CreatedTime);
        // The last representable close is still due even if another window cannot fit.
        if (e.EventTime.Value <= long.MaxValue - _intervalNanos)
        {
            _nextClose = e.EventTime.AddNanos(_intervalNanos);
        }
        // A provider names the final child by this exact close. The timer may run just before it arrives.
        if (_sourceInterval is > 0 && Builder.IsInitialized &&
            Builder.TsLast < e.EventTime)
        {
            _awaitingClose = e;
            return;
        }

        Finish(e.EventTime, e.CreatedTime);
    }

    private void Finish(UnixNanos closeTime, UnixNanos createdTime)
    {
        _sourceInterval = null;
        UnixNanos openTime = closeTime.AddNanos(-_intervalNanos);
        if (openTime < _watchingFrom)
        {
            Incomplete++;
            Builder.DiscardWindow(retainClose: true);
            return;
        }

        UnixNanos eventTime = _timestampOnClose ? closeTime : openTime;
        if (Builder.IsInitialized)
        {
            Handler(Builder.Build(eventTime, createdTime) with { TimestampOnOpen = !_timestampOnClose });
        }
        else if (_buildWithNoUpdates && Builder.HasLastClose)
        {
            Handler(Builder.BuildFromLastClose(eventTime, createdTime) with { TimestampOnOpen = !_timestampOnClose });
        }
    }
}
