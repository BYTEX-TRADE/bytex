"""IBS trend-dip reference implementation (offline, synthetic-data testing only).

Long-only spot idea, no leverage:
- Trend filter: close above EMA(trend_period) and EMA rising vs `slope_lookback` bars ago.
- Entry signal (bar close): Internal Bar Strength IBS=(close-low)/(high-low) <= entry_ibs
  (bar closed near its low) while trend filter holds.
- Exit signal (bar close): IBS >= exit_ibs, or close below EMA, or max_hold_bars reached.
- Protective stop (checked intrabar in simulator): entry - stop_atr * ATR(atr_period).
Signals are evaluated on closed bars; the simulator fills at the NEXT bar open.
This is research code, not financial advice and not a profit claim.
"""
from dataclasses import dataclass


@dataclass(frozen=True)
class Bar:
    open: float
    high: float
    low: float
    close: float
    volume: float = 0.0


@dataclass(frozen=True)
class Params:
    trend_period: int = 50
    slope_lookback: int = 10
    atr_period: int = 14
    entry_ibs: float = 0.20
    exit_ibs: float = 0.80
    stop_atr: float = 2.0
    max_hold_bars: int = 10
    position_fraction: float = 0.25  # of cash, spot, no leverage
    fee_rate: float = 0.001          # 0.1% per side, assumption
    slippage_rate: float = 0.0005    # 0.05% per fill, assumption


def ema_series(values, period):
    if period < 1:
        raise ValueError("period must be >= 1")
    k = 2.0 / (period + 1)
    out, prev = [], None
    for v in values:
        prev = v if prev is None else v * k + prev * (1 - k)
        out.append(prev)
    return out


def atr_series(bars, period):
    """Wilder ATR; None until `period` true ranges are available."""
    if period < 1:
        raise ValueError("period must be >= 1")
    out, prev_close, atr = [], None, None
    trs = []
    for b in bars:
        tr = b.high - b.low if prev_close is None else max(
            b.high - b.low, abs(b.high - prev_close), abs(b.low - prev_close))
        trs.append(tr)
        if len(trs) == period:
            atr = sum(trs) / period
        elif len(trs) > period:
            atr = (atr * (period - 1) + tr) / period
        out.append(atr)
        prev_close = b.close
    return out


def ibs(bar):
    rng = bar.high - bar.low
    return 0.5 if rng <= 0 else (bar.close - bar.low) / rng


def signals(bars, p=Params()):
    """Return list of 'enter'/'exit'/None per bar (decision at that bar's close)."""
    emas = ema_series([b.close for b in bars], p.trend_period)
    out = []
    for i, b in enumerate(bars):
        warm = i >= p.trend_period and i >= p.slope_lookback
        trend_up = warm and b.close > emas[i] and emas[i] > emas[i - p.slope_lookback]
        if trend_up and ibs(b) <= p.entry_ibs:
            out.append("enter")
        elif ibs(b) >= p.exit_ibs or (warm and b.close < emas[i]):
            out.append("exit")
        else:
            out.append(None)
    return out


def simulate(bars, p=Params(), start_cash=100_000.0):
    """Deterministic simulator. Fill at next bar open; stop checked before
    close-based exit on each held bar (conservative ordering)."""
    sig = signals(bars, p)
    atrs = atr_series(bars, p.atr_period)
    cash, qty, entry_price, entry_i, stop = start_cash, 0.0, None, None, None
    trades, equity = [], []
    pending = None
    for i, b in enumerate(bars):
        # 1) fill pending order at this bar's open
        if pending == "enter" and qty == 0 and atrs[i - 1] is not None:
            fill = b.open * (1 + p.slippage_rate)
            spend = cash * p.position_fraction
            qty = spend * (1 - p.fee_rate) / fill
            cash -= spend
            entry_price, entry_i = fill, i
            stop = fill - p.stop_atr * atrs[i - 1]
        elif pending == "exit" and qty > 0:
            fill = b.open * (1 - p.slippage_rate)
            proceeds = qty * fill * (1 - p.fee_rate)
            cash += proceeds
            trades.append({"entry_i": entry_i, "exit_i": i, "entry": entry_price,
                           "exit": fill, "qty": qty, "reason": "signal",
                           "pnl": proceeds - qty * entry_price / (1 - p.fee_rate)})
            qty, entry_price = 0.0, None
        pending = None
        # 2) intrabar stop (conservative: before any close-based decision)
        if qty > 0 and b.low <= stop:
            fill = stop * (1 - p.slippage_rate)
            proceeds = qty * fill * (1 - p.fee_rate)
            cash += proceeds
            trades.append({"entry_i": entry_i, "exit_i": i, "entry": entry_price,
                           "exit": fill, "qty": qty, "reason": "stop",
                           "pnl": proceeds - qty * entry_price / (1 - p.fee_rate)})
            qty, entry_price = 0.0, None
        # 3) decision at close -> pending for next open
        if qty == 0 and sig[i] == "enter":
            pending = "enter"
        elif qty > 0 and (sig[i] == "exit" or i - entry_i >= p.max_hold_bars):
            pending = "exit"
        equity.append(cash + qty * b.close)
    if qty > 0:  # mark final position at last close, labelled open
        trades.append({"entry_i": entry_i, "exit_i": None, "entry": entry_price,
                       "exit": bars[-1].close, "qty": qty, "reason": "open_at_end",
                       "pnl": qty * bars[-1].close - qty * entry_price / (1 - p.fee_rate)})
    peak, max_dd = -1e18, 0.0
    for e in equity:
        peak = max(peak, e)
        max_dd = max(max_dd, peak - e)
    closed = [t for t in trades if t["reason"] != "open_at_end"]
    wins = [t for t in closed if t["pnl"] > 0]
    gross_win = sum(t["pnl"] for t in wins)
    gross_loss = -sum(t["pnl"] for t in closed if t["pnl"] <= 0)
    return {
        "start_cash": start_cash,
        "end_equity_marked": round(equity[-1], 2) if equity else start_cash,
        "closed_trades": len(closed),
        "open_at_end": len(trades) - len(closed),
        "win_rate_closed": round(len(wins) / len(closed), 4) if closed else None,
        "profit_factor_closed": round(gross_win / gross_loss, 4) if gross_loss > 0 else None,
        "max_drawdown_marked": round(max_dd, 2),
        "exit_reasons": {r: sum(1 for t in trades if t["reason"] == r)
                         for r in sorted({t["reason"] for t in trades})},
        "trades": trades,
    }
