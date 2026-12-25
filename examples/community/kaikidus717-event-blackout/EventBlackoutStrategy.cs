using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.EventBlackout;

/// <summary>
/// Configuration of the event-blackout experiment. <see cref="BlackoutEnabled"/> is the only
/// difference between arm A (baseline) and arm B (the strategy).
/// </summary>
public sealed record EventBlackoutConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    // The experiment switch.
    public bool BlackoutEnabled { get; init; }

    public string CalendarPath { get; init; } = string.Empty;

    public int BlackoutBeforeMinutes { get; init; } = 120;

    public int BlackoutAfterMinutes { get; init; } = 120;

    // The strategy.
    public int BreakoutBars { get; init; } = 48;

    public int ExitBars { get; init; } = 24;

    public int AtrPeriod { get; init; } = 14;

    public decimal AtrStopMultiple { get; init; } = 2m;

    public decimal RiskFraction { get; init; } = 0.005m;

    public decimal ReferenceCapital { get; init; } = 100_000m;

    public decimal MaxNotionalFraction { get; init; } = 0.25m;

    public int CooldownBars { get; init; } = 4;
}

/// <summary>
/// Long-only Donchian breakout on hourly candles that refuses new entries inside a window
/// around scheduled US macro events. Every decision is taken on a closed candle and sent as
/// a market order: the strategy rests no stop and no limit order, so its results do not
/// depend on how the simulator fills working orders.
/// </summary>
public sealed class EventBlackoutStrategy : Strategy<EventBlackoutConfig>
{
    private const long NanosPerSecond = 1_000_000_000L;

    private readonly AverageTrueRange _atr;
    private readonly DonchianChannel _breakout;
    private readonly DonchianChannel _exit;
    private Instrument? _instrument;
    private long[] _events = [];
    private decimal _entry = decimal.MinValue;
    private int _barsSinceExit = int.MaxValue / 2;
    private int _entries;
    private int _suppressed;

    public EventBlackoutStrategy(EventBlackoutConfig config)
        : base(config)
    {
        _atr = new AverageTrueRange(config.AtrPeriod);
        _breakout = new DonchianChannel(config.BreakoutBars, true);
        _exit = new DonchianChannel(config.ExitBars, true);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }

        _events = Config.BlackoutEnabled ? LoadCalendar(Config.CalendarPath) : [];

        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        RegisterIndicatorForBars(Config.CandleSeries, _breakout);
        RegisterIndicatorForBars(Config.CandleSeries, _exit);
        SubscribeBars(Config.CandleSeries);

        Log.LogInformation(
            "EventBlackout arm={Arm} calendarEvents={Count} window=-{Before}m/+{After}m",
            Config.BlackoutEnabled ? "B" : "A",
            _events.Length,
            Config.BlackoutBeforeMinutes,
            Config.BlackoutAfterMinutes);
    }


    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || !_atr.IsInitialized || !_breakout.IsInitialized || !_exit.IsInitialized)
        {
            return;
        }

        if (_barsSinceExit < int.MaxValue / 2)
        {
            _barsSinceExit++;
        }

        decimal close = bar.Close.Value;
        decimal atr = _atr.Value;

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            bool stopped = _entry != decimal.MinValue && close < _entry - (Config.AtrStopMultiple * atr);
            bool trendGone = close < _exit.Lower;
            if (stopped || trendGone)
            {
                CloseAllPositions(Config.MarketKey);
                _entry = decimal.MinValue;
                _barsSinceExit = 0;
                Log.LogInformation("Exit {Time} close={Close} stopped={Stopped} lowBroke={LowBroke}", bar.EventTime, close, stopped, trendGone);
            }

            return;
        }

        if (!Portfolio.IsFlat(Config.MarketKey) || _barsSinceExit < Config.CooldownBars || atr <= 0m)
        {
            return;
        }

        if (close <= _breakout.Upper)
        {
            return;
        }

        if (Config.BlackoutEnabled && InBlackout(bar.EventTime.Value))
        {
            _suppressed++;
            return;
        }

        decimal riskPerUnit = Config.AtrStopMultiple * atr;
        decimal quantity = Config.ReferenceCapital * Config.RiskFraction / riskPerUnit;
        decimal notionalCap = Config.ReferenceCapital * Config.MaxNotionalFraction / close;
        if (quantity > notionalCap)
        {
            quantity = notionalCap;
        }

        if (quantity <= 0m)
        {
            return;
        }

        _entries++;
        SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(quantity)));
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.OrderSide == OrderSide.Buy)
        {
            _entry = e.LastPx.Value;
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
        Log.LogInformation("EventBlackout finished entries={Entries} suppressedByBlackout={Suppressed}", _entries, _suppressed);
    }


    private bool InBlackout(long now)
    {
        long before = (long)Config.BlackoutBeforeMinutes * UnixNanos.NanosPerMinute;
        long after = (long)Config.BlackoutAfterMinutes * UnixNanos.NanosPerMinute;
        foreach (long at in _events)
        {
            if (now >= at - before && now <= at + after)
            {
                return true;
            }
        }

        return false;
    }

    private static long[] LoadCalendar(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("blackoutEnabled is true but calendarPath is empty");
        }

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        if (!document.RootElement.TryGetProperty("events", out JsonElement events))
        {
            throw new InvalidOperationException($"calendar '{path}' has no 'events' array");
        }

        List<long> times = [];
        foreach (JsonElement item in events.EnumerateArray())
        {
            if (item.TryGetProperty("epochSeconds", out JsonElement seconds) && seconds.TryGetInt64(out long value))
            {
                times.Add(value * NanosPerSecond);
            }
        }

        if (times.Count == 0)
        {
            throw new InvalidOperationException($"calendar '{path}' has no event with an epochSeconds value");
        }

        times.Sort();
        return [.. times];
    }
}

