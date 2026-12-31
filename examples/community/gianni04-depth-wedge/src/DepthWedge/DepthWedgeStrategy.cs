using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace DepthWedge;

/// <summary>
/// Depth-wedge strategy: decisions on the book at T, one position at a time, direction from
/// <see cref="DepthWedgeModel"/>.
/// </summary>
public partial class DepthWedgeStrategy : Strategy<DepthWedgeConfig>
{
    private const long Second = 1_000_000_000L;
    private const long Minute = 60 * Second;
    private const long Day = 86_400 * Second;
    private const long Grid = 30 * Second;
    private const long MaxGap = 120 * Second;
    private const long FirstEntry = 15 * Minute;
    private const long LastEntry = (23 * 60 + 30) * Minute;
    private const long FlattenFrom = (23 * 60 + 50) * Minute;
    private const string Watchdog = "depthwedge-gap";
    private const string RepegTimer = "depthwedge-repeg";

    private readonly DepthWedgeModel _model;
    private readonly List<TradeTick> _trades = [];
    private ExecutionState _state = new();
    private bool _watchdogFired; // not saved: false after a restart is what makes the gap be handled

    public DepthWedgeStrategy(DepthWedgeConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        _model = new DepthWedgeModel(config);
    }

    /// <summary>Counters of this run.</summary>
    public DepthWedgeCounters Counters => _state.Counters;

    /// <summary>Signed position built from this strategy's own fills.</summary>
    public decimal NetPosition => _state.Position;

    /// <summary>True while an entry order is in flight or working.</summary>
    public bool HasPendingEntry => _state.EntryId is not null;

    protected override void OnStart()
    {
        SubscribeTradeTicks(Config.MarketKey);
        SubscribeFundingRates(Config.MarketKey);

        // The default 1 s snapshot timer would re-match a refilled book and invent fills.
        SubscribeOrderBook(Config.MarketKey, BookType.L2, interval: TimeSpan.FromDays(3650));
        if (_state.PrevBook > 0 && _state.PrevBook + MaxGap >= Clock.Timestamp.Value)
        {
            Arm(_state.PrevBook);
        }

        if (_state.RepegDue > Clock.Timestamp.Value)
        {
            ArmRepeg();
        }
    }

    protected override void OnTradeTick(TradeTick tick) => _trades.Add(tick);

    protected override void OnOrderBook(OrderBook book)
    {
        long now = Clock.Timestamp.Value;
        ForgetLostOrders();

        // A restored strategy has no watchdog for the gap it slept through: flatten now.
        if (_state.PrevBook > 0 && now - _state.PrevBook > MaxGap && !_watchdogFired)
        {
            OnGap();
        }

        _watchdogFired = false;

        _state.PrevBook = now;
        Arm(now);
        int signal = Math.Sign(Signal(book));
        Decide(book, signal, now);
        _trades.Clear();
    }

    /// <summary>Direction on this book: -1, 0 or +1. Overridden by execution tests to script signals.</summary>
    protected virtual int Signal(OrderBook book) => _model.OnBook(book);

    protected override void OnStop() =>
        Log.LogInformation("DEPTHWEDGE_SUMMARY {Summary}", JsonSerializer.Serialize(_state.Counters));

    protected override void OnReset()
    {
        base.OnReset();
        _state = new ExecutionState();
        _trades.Clear();
        _model.Reset();
    }

    protected override IDictionary<string, byte[]> OnSave() => new Dictionary<string, byte[]>(StringComparer.Ordinal)
    {
        ["execution"] = JsonSerializer.SerializeToUtf8Bytes(_state),
        ["model"] = _model.Save(),
        ["trades"] = JsonSerializer.SerializeToUtf8Bytes(_trades.Select(SavedTrade.From).ToArray()),
    };

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.TryGetValue("execution", out byte[]? execution))
        {
            _state = JsonSerializer.Deserialize<ExecutionState>(execution) ?? new ExecutionState();
        }

        if (state.TryGetValue("model", out byte[]? model))
        {
            _model.Load(model);
        }

        if (state.TryGetValue("trades", out byte[]? trades))
        {
            _trades.Clear();
            _trades.AddRange((JsonSerializer.Deserialize<SavedTrade[]>(trades) ?? []).Select(t => t.ToTick(Config.MarketKey)));
        }
    }

    private void Arm(long bookTime) => SetTimeAlert(Watchdog, new UnixNanos(bookTime + MaxGap + 1), _ => OnGap());

    private sealed record SavedTrade(decimal Price, byte PricePrecision, decimal Size, byte SizePrecision, int Aggressor, string Id, long Time)
    {
        public static SavedTrade From(TradeTick t) =>
            new(t.Price.Value, t.Price.Precision, t.Size.Value, t.Size.Precision, (int)t.Aggressor, t.TradeId.Value, t.EventTime.Value);

        public TradeTick ToTick(Bytex.Core.Model.Identifiers.MarketKey key) =>
            new(key, new Price(Price, PricePrecision), new Quantity(Size, SizePrecision), (AggressorSide)Aggressor,
                new Bytex.Core.Model.Identifiers.TradeId(Id), new UnixNanos(Time), new UnixNanos(Time));
    }
}
