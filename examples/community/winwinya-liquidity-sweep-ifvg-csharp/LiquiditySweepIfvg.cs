using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Winwinya.Strategies;

/// <summary>
/// Configuration for <see cref="LiquiditySweepIfvg"/>. Hours are UTC.
/// </summary>
public sealed record LiquiditySweepIfvgConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    /// <summary>Base 1-minute candle series; M3 and M15 bars are aggregated internally.</summary>
    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Asia session start hour (UTC), inclusive.</summary>
    public int AsiaStartHour { get; init; } = 0;

    /// <summary>Asia session end hour (UTC), exclusive; also the entry window start.</summary>
    public int AsiaEndHour { get; init; } = 3;

    /// <summary>Entry window end hour (UTC), exclusive. No setup may complete after this.</summary>
    public int WindowEndHour { get; init; } = 6;

    /// <summary>Minimum sweep penetration beyond the Asia high/low, in basis points of price.</summary>
    public decimal MinSweepBps { get; init; } = 1m;

    /// <summary>Minimum FVG gap size, in basis points of price.</summary>
    public decimal MinFvgBps { get; init; } = 0.5m;

    /// <summary>Maximum M3 bars to wait for the FVG inversion after it forms.</summary>
    public int MaxBarsWaitInvert { get; init; } = 20;

    /// <summary>Reward multiple of the stop distance (2 = 1:2 risk:reward).</summary>
    public decimal RrRatio { get; init; } = 2m;

    /// <summary>Move the stop to breakeven after this many R of favourable excursion.</summary>
    public decimal BreakevenAtR { get; init; } = 1m;

    /// <summary>Risk per trade as a percent of account equity (quote currency balance).</summary>
    public decimal RiskPercent { get; init; } = 1m;

    /// <summary>
    /// Skip entries whose stop distance is below this many basis points of price.
    /// On BTC spot taker fees (~10 bps/side) a stop under ~30 bps makes fees
    /// roughly 0.7R or more per round trip; this filter is the main adaptation
    /// from the original XAUUSD model. Set to 0 to disable.
    /// </summary>
    public decimal MinStopDistanceBps { get; init; } = 30m;

    /// <summary>Cap position notional at this fraction of equity.</summary>
    public decimal MaxNotionalFraction { get; init; } = 0.25m;

    /// <summary>Halt new entries for the day after this percent equity drawdown from day start.</summary>
    public decimal MaxDailyLossPercent { get; init; } = 5m;

    /// <summary>Minimum Asia range, in basis points, for the bias to count (volatility filter).</summary>
    public decimal MinAsiaRangeBps { get; init; } = 5m;

    /// <summary>Fallback equity (quote currency) if the account balance cannot be read.</summary>
    public decimal FallbackEquity { get; init; } = 100_000m;
}

/// <summary>
/// Liquidity sweep + IFVG (inverted fair value gap), ported faithfully from the
/// author's XAUUSD MetaTrader model ("EA Family") to the Bytex engine.
///
/// Model, once per UTC day:
/// 1. Asia session (default 00:00-03:00 UTC) sets a fade bias from open vs close:
///    Asia closes up -&gt; look to SELL; Asia closes down -&gt; look to BUY.
/// 2. Entry window (default 03:00-06:00 UTC): an M15 candle must sweep the Asia
///    high/low (penetrate it) and close back inside the range.
/// 3. After the sweep candle closes, the first M3 fair value gap in the sweep
///    direction must form and then be inverted by an M3 close through its far
///    edge, inside the window and within a fixed number of M3 bars. That close
///    triggers a market entry against the sweep.
/// 4. Stop beyond the sweep extreme, target 2R, breakeven at 1R, max one trade
///    per day, 5% daily-loss halt, 1% risk sizing.
///
/// Adaptations from the MT5 original are documented in the README. The two
/// deliberate behaviour fixes versus the original EA: setups expire at the
/// window end (the original could enter hours late), and only the first valid
/// FVG formed after the sweep candle close is used.
/// </summary>
public sealed class LiquiditySweepIfvg : Strategy<LiquiditySweepIfvgConfig>
{
    private enum Phase
    {
        CollectAsia,
        WaitSweep,
        WaitFvg,
        WaitInversion,
        DoneForDay,
    }

    private readonly record struct AggBar(DateTimeOffset Start, decimal Open, decimal High, decimal Low, decimal Close);

    private Instrument? _instrument;
    private Phase _state = Phase.CollectAsia;
    private DateOnly _day;
    private bool _dayInitialised;

    // Aggregation buckets for M3 / M15 built from the 1-minute base series.
    private AggBar? _m3Current;
    private AggBar? _m15Current;
    private readonly List<AggBar> _m3History = [];

    // Asia session
    private decimal _asiaOpen, _asiaClose, _asiaHigh, _asiaLow;
    private int _asiaBars;
    private int _bias; // +1 Asia up -> sell setup, -1 Asia down -> buy setup, 0 skip

    // Setup
    private int _sweepDir; // +1 swept up (sell), -1 swept down (buy)
    private decimal _sweepExtreme;
    private DateTimeOffset _sweepCloseTime;
    private decimal _fvgTop, _fvgBottom;
    private int _barsWaitedInvert;

    // Trade management
    private int _tradesToday;
    private decimal _dayStartEquity;
    private Order? _stopOrder;
    private decimal _entryPrice, _riskDist;
    private int _positionDir;
    private bool _breakevenDone;

    public LiquiditySweepIfvg(LiquiditySweepIfvgConfig config)
        : base(config)
    {
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }

        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        // Bar EventTime is the bar close time; the 1-minute bar that closes at
        // 03:01 opened at 03:00.
        DateTimeOffset closeTime = DateTimeOffset.FromUnixTimeMilliseconds(bar.EventTime.Value / UnixNanos.NanosPerMillisecond);
        DateTimeOffset openTime = closeTime.AddMinutes(-1);
        DateOnly day = DateOnly.FromDateTime(openTime.UtcDateTime);

        if (!_dayInitialised || day != _day)
        {
            ResetDay(day, bar.Close.Value);
        }

        ManageBreakeven(bar);
        Aggregate(bar, openTime);
    }

    private void ResetDay(DateOnly day, decimal price)
    {
        _day = day;
        _dayInitialised = true;
        _state = Phase.CollectAsia;
        _asiaBars = 0;
        _bias = 0;
        _sweepDir = 0;
        _barsWaitedInvert = 0;
        _tradesToday = 0;
        _dayStartEquity = Equity(price);
        _m3History.Clear();
    }

    private void Aggregate(Bar bar, DateTimeOffset openTime)
    {
        _m3Current = Fold(_m3Current, bar, openTime, 3, out AggBar? m3Done);
        _m15Current = Fold(_m15Current, bar, openTime, 15, out AggBar? m15Done);

        if (m15Done is { } m15)
        {
            OnM15(m15);
        }

        if (m3Done is { } m3)
        {
            OnM3(m3);
        }
    }

    private static AggBar? Fold(AggBar? current, Bar bar, DateTimeOffset openTime, int minutes, out AggBar? completed)
    {
        completed = null;
        long bucketMinutes = openTime.ToUnixTimeSeconds() / 60 / minutes * minutes;
        DateTimeOffset bucketStart = DateTimeOffset.FromUnixTimeSeconds(bucketMinutes * 60);

        if (current is { } c && c.Start != bucketStart)
        {
            completed = c;
            current = null;
        }

        if (current is null)
        {
            return new AggBar(bucketStart, bar.Open.Value, bar.High.Value, bar.Low.Value, bar.Close.Value);
        }

        AggBar cur = current.Value;
        return cur with
        {
            High = Math.Max(cur.High, bar.High.Value),
            Low = Math.Min(cur.Low, bar.Low.Value),
            Close = bar.Close.Value,
        };
    }

    private void OnM15(AggBar m15)
    {
        // Ignore buckets that started on a previous UTC day (they complete
        // after the day rollover reset).
        if (DateOnly.FromDateTime(m15.Start.UtcDateTime) != _day)
        {
            return;
        }

        int hour = m15.Start.Hour;
        if (_state == Phase.CollectAsia)
        {
            if (hour >= Config.AsiaStartHour && hour < Config.AsiaEndHour)
            {
                if (_asiaBars == 0)
                {
                    _asiaOpen = m15.Open;
                    _asiaHigh = m15.High;
                    _asiaLow = m15.Low;
                }
                else
                {
                    _asiaHigh = Math.Max(_asiaHigh, m15.High);
                    _asiaLow = Math.Min(_asiaLow, m15.Low);
                }

                _asiaClose = m15.Close;
                _asiaBars++;
                return;
            }

            // First M15 bar at/after Asia end: freeze the range and set bias.
            // Require most of the session to be present (12 M15 bars for 3h).
            int expected = (Config.AsiaEndHour - Config.AsiaStartHour) * 4;
            decimal mid = (_asiaHigh + _asiaLow) / 2m;
            decimal rangeBps = mid > 0 ? (_asiaHigh - _asiaLow) / mid * 10_000m : 0m;
            if (_asiaBars < expected - 2 || rangeBps < Config.MinAsiaRangeBps || _asiaClose == _asiaOpen)
            {
                _state = Phase.DoneForDay;
                Log.LogInformation("Asia session unusable (bars={Bars}, rangeBps={Range:F1}); skipping day.", _asiaBars, rangeBps);
                return;
            }

            _bias = _asiaClose > _asiaOpen ? 1 : -1;
            _state = Phase.WaitSweep;
            Log.LogInformation(
                "Asia range {Low}-{High}, bias {Bias} (fade).",
                _asiaLow, _asiaHigh, _bias > 0 ? "up->sell" : "down->buy");
            // Fall through: this bar is already inside the entry window.
        }

        if (_state != Phase.WaitSweep)
        {
            return;
        }

        if (hour >= Config.WindowEndHour)
        {
            _state = Phase.DoneForDay;
            return;
        }

        decimal minSweep = m15.Close * Config.MinSweepBps / 10_000m;
        if (_bias > 0 && m15.High > _asiaHigh + minSweep && m15.Close < _asiaHigh)
        {
            _sweepDir = 1;
            _sweepExtreme = m15.High;
        }
        else if (_bias < 0 && m15.Low < _asiaLow - minSweep && m15.Close > _asiaLow)
        {
            _sweepDir = -1;
            _sweepExtreme = m15.Low;
        }
        else
        {
            return;
        }

        _sweepCloseTime = m15.Start.AddMinutes(15);
        _state = Phase.WaitFvg;
        Log.LogInformation("Liquidity sweep {Dir} extreme {Extreme} at {Time:HH:mm} UTC.", _sweepDir > 0 ? "up" : "down", _sweepExtreme, m15.Start);
    }

    private void OnM3(AggBar m3)
    {
        _m3History.Add(m3);
        if (_m3History.Count > 64)
        {
            _m3History.RemoveAt(0);
        }

        if (_state is not (Phase.WaitFvg or Phase.WaitInversion))
        {
            return;
        }

        // Hard window timeout: no setup may complete outside the entry window.
        if (m3.Start.Hour >= Config.WindowEndHour)
        {
            _state = Phase.DoneForDay;
            Log.LogInformation("Setup expired at window end.");
            return;
        }

        if (_state == Phase.WaitFvg)
        {
            // First valid FVG formed strictly after the sweep candle closed.
            if (_m3History.Count < 3)
            {
                return;
            }

            AggBar a = _m3History[^3];
            AggBar c = _m3History[^1];
            if (c.Start < _sweepCloseTime)
            {
                return;
            }

            decimal minGap = c.Close * Config.MinFvgBps / 10_000m;
            if (_sweepDir > 0 && c.Low > a.High + minGap)
            {
                // Bullish FVG in the sweep direction; sell on inversion below it.
                _fvgBottom = a.High;
                _fvgTop = c.Low;
            }
            else if (_sweepDir < 0 && c.High < a.Low - minGap)
            {
                // Bearish FVG in the sweep direction; buy on inversion above it.
                _fvgBottom = c.High;
                _fvgTop = a.Low;
            }
            else
            {
                return;
            }

            _barsWaitedInvert = 0;
            _state = Phase.WaitInversion;
            Log.LogInformation("FVG {Bottom}-{Top} formed; waiting for inversion.", _fvgBottom, _fvgTop);
            return;
        }

        // WaitInversion
        _barsWaitedInvert++;
        bool inverted = _sweepDir > 0 ? m3.Close < _fvgBottom : m3.Close > _fvgTop;
        if (inverted)
        {
            Enter(m3.Close);
            _state = Phase.DoneForDay;
        }
        else if (_barsWaitedInvert >= Config.MaxBarsWaitInvert)
        {
            _state = Phase.DoneForDay;
            Log.LogInformation("FVG not inverted within {Bars} M3 bars; setup cancelled.", Config.MaxBarsWaitInvert);
        }
    }

    private void Enter(decimal price)
    {
        if (_instrument is null || _tradesToday >= 1)
        {
            return;
        }

        decimal equity = Equity(price);
        if (_dayStartEquity > 0 && equity < _dayStartEquity * (1m - Config.MaxDailyLossPercent / 100m))
        {
            Log.LogWarning("Daily loss halt hit; no entry.");
            return;
        }

        bool isBuy = _sweepDir < 0;
        decimal buffer = price * 0.5m / 10_000m; // 0.5 bp beyond the sweep extreme
        decimal stop = isBuy ? _sweepExtreme - buffer : _sweepExtreme + buffer;
        decimal riskDist = Math.Abs(price - stop);
        if (riskDist <= 0)
        {
            return;
        }

        decimal stopBps = riskDist / price * 10_000m;
        if (stopBps < Config.MinStopDistanceBps)
        {
            Log.LogInformation("Stop distance {Bps:F1} bps below minimum {Min} bps; skipping (fees would dominate).", stopBps, Config.MinStopDistanceBps);
            return;
        }

        decimal target = isBuy ? price + Config.RrRatio * riskDist : price - Config.RrRatio * riskDist;
        decimal qty = equity * Config.RiskPercent / 100m / riskDist;
        decimal maxQty = equity * Config.MaxNotionalFraction / price;
        qty = Math.Min(qty, maxQty);
        if (qty <= 0)
        {
            return;
        }

        OrderList bracket = OrderFactory.BracketOrder(
            Config.MarketKey,
            isBuy ? OrderSide.Buy : OrderSide.Sell,
            _instrument.MakeQuantity(qty),
            _instrument.MakePrice(stop),
            _instrument.MakePrice(target));
        SubmitOrderList(bracket);

        _stopOrder = bracket.Orders.Count > 1 ? bracket.Orders[1] : null;
        _entryPrice = price;
        _riskDist = riskDist;
        _positionDir = isBuy ? 1 : -1;
        _breakevenDone = false;
        _tradesToday++;
        Log.LogInformation(
            "Entry {Side} qty {Qty:F6} @ ~{Price} stop {Stop} target {Target} (risk {Risk:F2}%).",
            isBuy ? "BUY" : "SELL", qty, price, stop, target, Config.RiskPercent);
    }

    private void ManageBreakeven(Bar bar)
    {
        if (_breakevenDone || _stopOrder is null || _instrument is null || _positionDir == 0)
        {
            return;
        }

        if (Portfolio.IsFlat(Config.MarketKey))
        {
            return;
        }

        decimal trigger = _entryPrice + _positionDir * Config.BreakevenAtR * _riskDist;
        bool reached = _positionDir > 0 ? bar.High.Value >= trigger : bar.Low.Value <= trigger;
        if (!reached)
        {
            return;
        }

        decimal buffer = _entryPrice * 0.5m / 10_000m;
        decimal newStop = _entryPrice + _positionDir * buffer;
        ModifyOrder(_stopOrder, triggerPrice: _instrument.MakePrice(newStop));
        _breakevenDone = true;
        Log.LogInformation("Breakeven: stop moved to {Stop}.", newStop);
    }

    private decimal Equity(decimal price)
    {
        try
        {
            var account = Cache.AccountForVenue(Config.MarketKey.Venue);
            decimal? quote = account?.BalanceTotal(Currencies.USDT)?.Amount;
            if (quote is > 0)
            {
                decimal baseQty = account?.BalanceTotal(Currencies.BTC)?.Amount ?? 0m;
                return quote.Value + baseQty * price;
            }
        }
        catch (Exception ex)
        {
            Log.LogWarning(ex, "Could not read account balance; using fallback equity.");
        }

        return Config.FallbackEquity;
    }

    protected override void OnOrderFilled(OrderFilled e) =>
        Log.LogInformation("Filled {Side} {Qty} @ {Px} ({Liquidity})", e.OrderSide, e.LastQty, e.LastPx, e.LiquiditySide);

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
