using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Babyhex7.LiquidityGatedBookPressure;

/// <summary>
/// A breakout that reads the order book twice: once to decide whether the book's pressure behind the breakout can be
/// trusted, and again to decide how much can be traded and when. Long on an upside breakout with bid pressure, short
/// (when allowed) on a downside breakout with ask pressure, mirrored in every rule. See README.md.
/// </summary>
public sealed class LiquidityGatedBookPressure : Strategy<LiquidityGatedBookPressureConfig>
{
    private enum Phase
    {
        Flat,
        Entering,
        Open,
        Exiting,
    }

    private readonly BookImbalance _imbalance;
    private readonly RiskGovernor _governor;
    private readonly List<decimal> _closes = [];
    private readonly List<decimal> _askDepths = [];
    private readonly List<decimal> _bidDepths = [];
    private readonly decimal _pressureAlpha;
    private readonly decimal _trendAlpha;
    private readonly int _history;

    private Instrument? _instrument;
    private Currency? _quote;
    private Currency? _base;

    // Session state, reset at every gap in the data.
    private UnixNanos _lastBookUpdate;
    private long _lastBookSecond = long.MinValue;
    private long _sessionStartSecond;
    private long _currentMinute = long.MinValue;
    private decimal _lastCloseCandidate;
    private decimal _askDepth;
    private decimal _bidDepth;
    private decimal _pressure;
    private bool _pressureSeeded;
    private decimal _trend;
    private bool _trendSeeded;
    private bool _armedUp;
    private bool _armedDown;

    // Trade state. _dir is +1 for a long, -1 for a short.
    private Phase _phase = Phase.Flat;
    private int _dir;
    private ClientOrderId? _inFlight;
    private decimal _held;
    private decimal _parentTarget;
    private decimal _entryFilled;
    private decimal _entryCost;
    private decimal _tradeCashFlow;
    private decimal _arrivalMid;
    private decimal _stopPrice;
    private decimal _stopDistance;
    private decimal _targetPrice;
    private bool _breakevenMoved;
    private bool _urgentExit;
    private string _exitReason = "";
    private long _entryDeadlineSecond;
    private long _entrySecond;
    private decimal _exitArrivalMid;

    // Run totals for the summary logged at stop.
    private int _signals;
    private int _refusedExitLiquidity;
    private int _refusedRisk;
    private int _refusedThinBook;
    private int _entries;
    private int _longs;
    private int _shorts;
    private int _abandonedEntries;
    private int _children;
    private int _trades;
    private int _winners;
    private decimal _entrySlippageNotional;
    private decimal _entryNotional;
    private decimal _exitSlippageNotional;
    private decimal _exitNotional;

    public LiquidityGatedBookPressure(LiquidityGatedBookPressureConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _imbalance = new BookImbalance(config.BookLevels);
        _governor = new RiskGovernor(config.SessionLossLimit, config.LossStreakForCooldown, TimeSpan.FromMinutes(config.CooldownMinutes));
        _pressureAlpha = 2m / (config.PressureSmoothing + 1);
        _trendAlpha = config.TrendMinutes > 0 ? 2m / (config.TrendMinutes + 1) : 0m;
        _history = Math.Max(Math.Max(config.BreakoutMinutes, config.VolMinutes + 1), 2);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found; the strategy stays idle.", Config.MarketKey);
            return;
        }

        _quote = Currency.FromCode(Config.QuoteCurrency);
        _base = Currency.FromCode(Config.BaseCurrency);
        SubscribeOrderBook(Config.MarketKey, BookType.L2, Config.BookLevels, TimeSpan.FromSeconds(Config.SampleSeconds));
    }

    protected override void OnOrderBook(OrderBook book)
    {
        if (_instrument is null || book.MidPrice is not { } mid || mid <= 0m)
        {
            return;
        }

        // Snapshots arrive on a timer, re-published from the cache whether or not the book changed, also across a gap
        // in the data. Time is therefore the book's own last update, and a book that has not changed is skipped:
        // otherwise a gap is never seen and stale books fill the one-minute history.
        if (book.TsLast == _lastBookUpdate)
        {
            return;
        }

        _lastBookUpdate = book.TsLast;
        DateTimeOffset now = book.TsLast.ToDateTimeOffset();
        long second = book.TsLast.ToSeconds();
        if (_lastBookSecond == long.MinValue || second - _lastBookSecond > Config.SessionGapSeconds)
        {
            StartSession(second, mid);
        }

        _lastBookSecond = second;
        _imbalance.Update(book);
        if (_imbalance.IsInitialized)
        {
            _pressure = _pressureSeeded ? _pressure + _pressureAlpha * (_imbalance.Value - _pressure) : _imbalance.Value;
            _pressureSeeded = true;
        }

        RollMinute(second);
        _lastCloseCandidate = mid;
        _askDepth = BookLiquidity.Notional(book.Asks(Config.BookLevels));
        _bidDepth = BookLiquidity.Notional(book.Bids(Config.BookLevels));

        switch (_phase)
        {
            case Phase.Flat:
                ConsiderEntry(book, mid, now, second);
                break;
            case Phase.Entering:
                ContinueEntry(book, mid, second);
                break;
            case Phase.Open:
                ManagePosition(mid, now, second);
                break;
            case Phase.Exiting:
                ContinueExit(book, mid);
                break;
        }
    }

    private void StartSession(long second, decimal mid)
    {
        _sessionStartSecond = second;
        _currentMinute = long.MinValue;
        _closes.Clear();
        _askDepths.Clear();
        _bidDepths.Clear();
        _pressureSeeded = false;
        _trendSeeded = false;
        _armedUp = false;
        _armedDown = false;
        _imbalance.Reset();
        _governor.StartSession(Equity(mid));
        Log.LogInformation("Session starts at {Time:o}", Clock.Timestamp.ToDateTimeOffset());

        if (_held > 0m && _phase != Phase.Exiting)
        {
            // Should not happen: positions are closed before the end of each data day. Close at once if it does.
            BeginExit("data gap with an open position", urgent: true, mid);
        }
    }

    private void RollMinute(long second)
    {
        long minute = second / 60;
        if (minute == _currentMinute)
        {
            return;
        }

        if (_currentMinute != long.MinValue)
        {
            // The last mid and depths seen in the finished minute close it.
            decimal close = _lastCloseCandidate;
            _closes.Add(close);
            if (_closes.Count > _history + 1)
            {
                _closes.RemoveAt(0);
            }

            Push(_askDepths, _askDepth);
            Push(_bidDepths, _bidDepth);
            if (_trendAlpha > 0m)
            {
                _trend = _trendSeeded ? _trend + _trendAlpha * (close - _trend) : close;
                _trendSeeded = true;
            }
        }

        _currentMinute = minute;
    }

    private void Push(List<decimal> window, decimal value)
    {
        window.Add(value);
        if (window.Count > Config.DepthWindowMinutes)
        {
            window.RemoveAt(0);
        }
    }

    private void ConsiderEntry(OrderBook book, decimal mid, DateTimeOffset now, long second)
    {
        if ((second - _sessionStartSecond) < Config.WarmupMinutes * 60L || _closes.Count < Config.BreakoutMinutes || !_pressureSeeded)
        {
            return;
        }

        (decimal high, decimal low) = Range();
        if (mid <= high)
        {
            _armedUp = true;
        }

        if (mid >= low)
        {
            _armedDown = true;
        }

        int dir = 0;
        if (mid > high && _armedUp && _pressure >= Config.PressureThreshold)
        {
            dir = 1;
        }
        else if (Config.AllowShort && mid < low && _armedDown && _pressure <= -Config.PressureThreshold)
        {
            dir = -1;
        }

        if (dir == 0 || now.TimeOfDay >= Config.NoEntryAfterUtc)
        {
            return;
        }

        if (Config.TrendMinutes > 0 && (!_trendSeeded || dir * (mid - _trend) <= 0m))
        {
            return;
        }

        // Whichever way it goes, this breakout is used up: it re-arms only after the mid is back inside the range.
        Disarm(dir);

        if (Config.DepthQualityRatio > 0m && !DeepEnough(dir))
        {
            // Pressure measured on a thin book is a ratio of small numbers; in-sample it carried no information.
            _refusedThinBook++;
            return;
        }

        _signals++;
        if (_governor.Refusal(now) is { } refusal)
        {
            _refusedRisk++;
            Log.LogInformation("Signal {Dir} at {Mid} refused: {Reason}", Name(dir), mid, refusal);
            return;
        }

        decimal sigma = OneMinuteVolatility();
        decimal horizon = DecimalMathEx.Sqrt(Config.StopHorizonMinutes);
        decimal stopDistance = Math.Max(Config.StopVolMultiple * sigma * horizon * mid, Config.MinStopBps / 10_000m * mid);
        decimal equity = Equity(mid);
        decimal riskQty = Config.RiskFraction * equity / stopDistance;
        decimal capQty = Config.MaxNotionalFraction * equity / mid;
        decimal freeQuote = Account?.BalanceFree(_quote)?.Amount ?? 0m;
        decimal cashQty = freeQuote / (mid * (1m + _instrument!.TakerFee));
        decimal parent = _instrument.MakeQuantity(Math.Min(Math.Min(riskQty, capQty), cashQty)).Value;
        if (parent <= 0m || (_instrument.MinQuantity is { } min && parent < min.Value))
        {
            return;
        }

        if (Config.Execution == ExecutionMode.LiquidityGated)
        {
            // The side that would take the position back: bids for a long, asks for a short.
            List<BookLevel> exitSide = dir > 0 ? [.. book.Bids(Config.BookLevels)] : [.. book.Asks(Config.BookLevels)];
            decimal exitable = BookLiquidity.QuantityWithinSlippage(exitSide, mid, Config.ExitCheckSlippageBps, buying: dir < 0);
            if (exitable < parent)
            {
                _refusedExitLiquidity++;
                Log.LogInformation("Signal {Dir} at {Mid} refused: the visible exit side takes {Exitable} within {Bps} bps, position would be {Parent}",
                    Name(dir), mid, exitable, Config.ExitCheckSlippageBps, parent);
                return;
            }
        }

        _entries++;
        if (dir > 0)
        {
            _longs++;
        }
        else
        {
            _shorts++;
        }

        _phase = Phase.Entering;
        _dir = dir;
        _stopDistance = stopDistance;
        _parentTarget = parent;
        _entryFilled = 0m;
        _entryCost = 0m;
        _tradeCashFlow = 0m;
        _arrivalMid = mid;
        _entrySecond = second;
        _entryDeadlineSecond = second + Config.EntryDeadlineSeconds;
        Log.LogInformation("Entry {Dir}: range {Low}-{High} mid {Mid} pressure {Pressure} parent {Qty} stop distance {Stop}",
            Name(dir), low, high, mid, Round(_pressure), parent, Round(_stopDistance));
        ContinueEntry(book, mid, second);
    }

    private void Disarm(int dir)
    {
        if (dir > 0)
        {
            _armedUp = false;
        }
        else
        {
            _armedDown = false;
        }
    }

    private void ContinueEntry(OrderBook book, decimal mid, long second)
    {
        if (_inFlight is not null)
        {
            return;
        }

        decimal remaining = _parentTarget - _entryFilled;
        bool done = remaining <= 0m || (_instrument!.MinQuantity is { } min && remaining < min.Value);
        if (!done && second > _entryDeadlineSecond)
        {
            done = true;
            if (_entryFilled == 0m)
            {
                _abandonedEntries++;
            }

            Log.LogInformation("Entry deadline: filled {Filled} of {Target}", _entryFilled, _parentTarget);
        }

        if (done)
        {
            FinishEntry();
            return;
        }

        decimal child = remaining;
        if (Config.Execution == ExecutionMode.LiquidityGated)
        {
            // Children wait while pressure turns against the entry.
            if (_dir * _pressure < Config.ChildPressureFloor)
            {
                return;
            }

            List<BookLevel> takeSide = _dir > 0 ? [.. book.Asks(Config.BookLevels)] : [.. book.Bids(Config.BookLevels)];
            child = Math.Min(child, ChildCap(takeSide, mid, buying: _dir > 0, Config.MaxChildSlippageBps));
        }

        Submit(_dir > 0 ? OrderSide.Buy : OrderSide.Sell, child);
    }

    private void FinishEntry()
    {
        if (_entryFilled <= 0m)
        {
            _phase = Phase.Flat;
            return;
        }

        decimal average = _entryCost / _entryFilled;
        _entryNotional += _entryCost;
        _entrySlippageNotional += _dir * (_entryCost - _entryFilled * _arrivalMid);
        _stopPrice = average - _dir * _stopDistance;
        _targetPrice = average + _dir * Config.TargetR * _stopDistance;
        _breakevenMoved = false;
        _phase = Phase.Open;
        Log.LogInformation("{Dir} {Qty} at {Avg} (arrival mid {Arrival}); stop {Stop} target {Target}",
            Name(_dir), _entryFilled, Round(average), _arrivalMid, Round(_stopPrice), Round(_targetPrice));
    }

    private void ManagePosition(decimal mid, DateTimeOffset now, long second)
    {
        decimal average = _entryCost / _entryFilled;
        if (!_breakevenMoved && _dir * (mid - average) >= Config.BreakevenAtR * _stopDistance)
        {
            // Entry plus both taker fees, so a trade that reached the breakeven trigger does not turn into a loss.
            _stopPrice = average * (1m + _dir * 2m * _instrument!.TakerFee);
            _breakevenMoved = true;
        }

        if (_dir * (mid - _stopPrice) <= 0m)
        {
            BeginExit(_breakevenMoved ? "breakeven stop" : "stop", urgent: true, mid);
        }
        else if (_dir * (mid - _targetPrice) >= 0m)
        {
            BeginExit("target", urgent: false, mid);
        }
        else if (now.TimeOfDay >= Config.FlattenAtUtc)
        {
            BeginExit("end of data day", urgent: true, mid);
        }
        else if (second - _entrySecond >= Config.MaxHoldMinutes * 60L)
        {
            BeginExit("time stop", urgent: false, mid);
        }
    }

    private void BeginExit(string reason, bool urgent, decimal mid)
    {
        _phase = Phase.Exiting;
        _exitReason = reason;
        _urgentExit = urgent;
        _exitArrivalMid = mid;
        Log.LogInformation("Exit ({Reason}) at mid {Mid}", reason, mid);
    }

    private void ContinueExit(OrderBook book, decimal mid)
    {
        if (_inFlight is not null)
        {
            return;
        }

        decimal held = _instrument!.MakeQuantity(_held).Value;
        if (held <= 0m || (_instrument.MinQuantity is { } min && held < min.Value))
        {
            FinishTrade();
            return;
        }

        decimal child = held;
        if (Config.Execution == ExecutionMode.LiquidityGated)
        {
            decimal bound = _urgentExit ? Config.UrgentChildSlippageBps : Config.MaxChildSlippageBps;
            List<BookLevel> takeSide = _dir > 0 ? [.. book.Bids(Config.BookLevels)] : [.. book.Asks(Config.BookLevels)];
            child = Math.Min(child, ChildCap(takeSide, mid, buying: _dir < 0, bound));
        }

        Submit(_dir > 0 ? OrderSide.Sell : OrderSide.Buy, child);
    }

    private void FinishTrade()
    {
        _trades++;
        decimal net = _tradeCashFlow;
        if (net > 0m)
        {
            _winners++;
        }

        _governor.RecordTrade(net, Clock.Timestamp.ToDateTimeOffset());
        Log.LogInformation("Trade closed ({Reason}): net {Net} {Currency}", _exitReason, Round(net), Config.QuoteCurrency);
        _phase = Phase.Flat;
        _held = 0m;
        _dir = 0;
    }

    private decimal ChildCap(IReadOnlyList<BookLevel> levels, decimal mid, bool buying, decimal slippageBps)
    {
        decimal withinSlippage = BookLiquidity.QuantityWithinSlippage(levels, mid, slippageBps, buying);
        decimal visible = 0m;
        foreach (BookLevel level in levels)
        {
            visible += level.Size.Value;
        }

        return Math.Min(withinSlippage, Config.MaxChildShareOfVisible * visible);
    }

    private void Submit(OrderSide side, decimal quantity)
    {
        Quantity qty = _instrument!.MakeQuantity(quantity);
        if (qty.Value <= 0m || (_instrument.MinQuantity is { } min && qty < min))
        {
            return;
        }

        MarketOrder order = OrderFactory.Market(Config.MarketKey, side, qty);
        _inFlight = order.ClientOrderId;
        _children++;
        SubmitOrder(order);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        ArgumentNullException.ThrowIfNull(e);
        decimal qty = e.LastQty.Value;
        decimal px = e.LastPx.Value;
        decimal fee = e.Commission.Currency.Equals(_quote) ? e.Commission.Amount : e.Commission.Amount * px;

        // Cash view of the round trip: a buy pays, a sell receives, both pay the fee. This is the realized PnL for a
        // long and for a short alike once the position is flat.
        _tradeCashFlow += (e.IsBuy ? -qty * px : qty * px) - fee;

        bool entering = (e.IsBuy ? 1 : -1) == _dir;
        if (entering)
        {
            _held += qty;
            _entryFilled += qty;
            _entryCost += qty * px;
        }
        else
        {
            _held -= qty;
            _exitNotional += qty * px;
            _exitSlippageNotional += _dir * qty * (_exitArrivalMid - px);
        }

        if (Cache.Order(e.ClientOrderId) is not { IsOpen: true })
        {
            _inFlight = null;
        }
    }

    protected override void OnOrderDenied(OrderDenied e) => Release(e.ClientOrderId, "denied", e.Reason);

    protected override void OnOrderRejected(OrderRejected e) => Release(e.ClientOrderId, "rejected", e.Reason);

    protected override void OnOrderCanceled(OrderCanceled e) => Release(e.ClientOrderId, "canceled", null);

    protected override void OnOrderExpired(OrderExpired e) => Release(e.ClientOrderId, "expired", null);

    private void Release(ClientOrderId id, string what, string? reason)
    {
        if (_inFlight == id)
        {
            _inFlight = null;
            Log.LogWarning("Child {Id} {What}: {Reason}", id, what, reason);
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
        decimal entryBps = _entryNotional == 0m ? 0m : _entrySlippageNotional / _entryNotional * 10_000m;
        decimal exitBps = _exitNotional == 0m ? 0m : _exitSlippageNotional / _exitNotional * 10_000m;
        Log.LogInformation(
            "SUMMARY mode={Mode} signals={Signals} refusedThinBook={RefusedThin} refusedExitLiquidity={RefusedLiq} refusedRisk={RefusedRisk} entries={Entries} longs={Longs} shorts={Shorts} abandoned={Abandoned} trades={Trades} winners={Winners} children={Children} entrySlippageBps={EntryBps} exitSlippageBps={ExitBps} entrySlippageUsdt={EntryUsdt} exitSlippageUsdt={ExitUsdt}",
            Config.Execution, _signals, _refusedThinBook, _refusedExitLiquidity, _refusedRisk, _entries, _longs, _shorts, _abandonedEntries, _trades, _winners, _children,
            Round(entryBps), Round(exitBps), Round(_entrySlippageNotional), Round(_exitSlippageNotional));
    }

    /// <summary>Highest and lowest one-minute mid close of the last <see cref="LiquidityGatedBookPressureConfig.BreakoutMinutes"/>.</summary>
    private (decimal High, decimal Low) Range()
    {
        decimal high = decimal.MinValue;
        decimal low = decimal.MaxValue;
        for (int i = _closes.Count - Config.BreakoutMinutes; i < _closes.Count; i++)
        {
            high = Math.Max(high, _closes[i]);
            low = Math.Min(low, _closes[i]);
        }

        return (high, low);
    }

    /// <summary>The side the breakout runs into (asks for a long, bids for a short) is not thin against its own recent median.</summary>
    private bool DeepEnough(int dir)
    {
        List<decimal> window = dir > 0 ? _askDepths : _bidDepths;
        if (window.Count < Config.DepthWindowMinutes / 2)
        {
            return false;
        }

        decimal now = dir > 0 ? _askDepth : _bidDepth;
        return now >= Config.DepthQualityRatio * DecimalMathEx.Median(window);
    }

    private decimal OneMinuteVolatility()
    {
        int n = Math.Min(Config.VolMinutes, _closes.Count - 1);
        List<decimal> returns = new(n);
        for (int i = _closes.Count - n; i < _closes.Count; i++)
        {
            returns.Add(_closes[i] / _closes[i - 1] - 1m);
        }

        return DecimalMathEx.StdDev(returns);
    }

    private Account? Account => Portfolio.Account(_instrument!.Venue);

    /// <summary>Quote balance plus any base balance at the mid. Only read while flat, so no open position is left out.</summary>
    private decimal Equity(decimal mid)
    {
        Account? account = Account;
        if (account is null)
        {
            return 0m;
        }

        decimal quote = account.BalanceTotal(_quote)?.Amount ?? 0m;
        decimal held = account.BalanceTotal(_base)?.Amount ?? 0m;
        return quote + held * mid;
    }

    private static string Name(int dir) => dir > 0 ? "long" : "short";

    private static string Round(decimal value) => Math.Round(value, 4).ToString(CultureInfo.InvariantCulture);
}
