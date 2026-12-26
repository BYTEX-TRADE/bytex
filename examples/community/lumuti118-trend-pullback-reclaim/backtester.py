#!/usr/bin/env python3
"""Stdlib-only reference simulator for the Trend Pullback Reclaim strategy.

This mirrors the rules in strategy.json (Bytex document format v2) so the
logic can be checked without the .NET engine. It is NOT the Bytex engine and
its numbers are NOT an engine backtest result. Data is synthetic by default;
a real OHLCV CSV can be supplied with --csv. No live-trading code, no API
keys, no network.

Execution model (deliberately conservative, stated so it can be challenged):
signal at bar close -> fill at NEXT bar open (+slippage), never the signal
bar's own close; an order whose next open is already at/below its stop is
skipped; a bar that gaps through the stop fills at that bar's open, not at
the stop; a gap through the target still fills only at the target; stop is
checked before target inside a bar; breakeven armed intrabar applies from
the next bar; no re-entry signal on the bar a position exits. Whether the
engine fills a barClose market order exactly this way is an assumption to
confirm against the engine result, not a verified fact.
"""
import argparse, csv, json, math, random, statistics
from collections import deque
from dataclasses import dataclass, field

@dataclass
class Bar:
    ts: int; open: float; high: float; low: float; close: float; volume: float = 0.0

@dataclass
class Params:
    ema_fast: int = 20
    ema_trend: int = 100
    rsi_period: int = 14
    rsi_cap: float = 65.0
    atr_period: int = 14
    range_lookback: int = 20
    stop_buffer_atr: float = 0.5
    target_r: float = 2.0
    breakeven_after_r: float = 1.0
    time_stop_bars: int = 120
    risk_pct: float = 0.5          # % of equity risked to the stop
    max_notional_pct: float = 25.0  # hard cap: position notional <= 25% equity
    fee_pct: float = 0.10           # per side
    slippage_bps: float = 2.0
    start_equity: float = 100_000.0

def ema_series(values, period):
    if period < 1: raise ValueError("period")
    k = 2.0 / (period + 1)
    out, cur = [], None
    for i, v in enumerate(values):
        cur = v if cur is None else v * k + cur * (1 - k)
        out.append(cur if i >= period - 1 else None)
    return out

def rsi_series(closes, period=14):
    out = [None] * len(closes)
    if len(closes) <= period: return out
    gains = losses = 0.0
    for i in range(1, period + 1):
        d = closes[i] - closes[i - 1]
        gains += max(d, 0.0); losses += max(-d, 0.0)
    gains /= period; losses /= period
    out[period] = 100.0 if losses == 0 else 100 - 100 / (1 + gains / losses)
    for i in range(period + 1, len(closes)):
        d = closes[i] - closes[i - 1]
        gains = (gains * (period - 1) + max(d, 0.0)) / period
        losses = (losses * (period - 1) + max(-d, 0.0)) / period
        out[i] = 100.0 if losses == 0 else 100 - 100 / (1 + gains / losses)
    return out

def atr_series(bars, period=14):
    out = [None] * len(bars)
    if len(bars) <= period: return out
    trs = []
    for i in range(1, len(bars)):
        b, p = bars[i], bars[i - 1]
        trs.append(max(b.high - b.low, abs(b.high - p.close), abs(b.low - p.close)))
    cur = sum(trs[:period]) / period
    out[period] = cur
    for i in range(period + 1, len(bars)):
        cur = (cur * (period - 1) + trs[i - 1]) / period
        out[i] = cur
    return out

def synthetic_bars(n=20000, seed=20261226, start=67000.0):
    """Deterministic regime-switching hourly bars. Synthetic: proves the rules
    execute across regimes; says nothing about live BTCUSDT."""
    rng = random.Random(seed)
    regimes = [(0.0006, 0.004), (-0.0005, 0.005), (0.0, 0.0025), (0.0002, 0.009)]
    bars, price = [], start
    for i in range(n):
        drift, vol = regimes[(i // 2000) % len(regimes)]
        shock = rng.gauss(drift, vol)
        o = price; c = max(100.0, o * math.exp(shock))
        h = max(o, c) * (1 + abs(rng.gauss(0, vol / 2)))
        l = min(o, c) * (1 - abs(rng.gauss(0, vol / 2)))
        bars.append(Bar(1767225600 + i * 3600, o, h, l, c, rng.uniform(10, 100)))
        price = c
    return bars

def load_csv(path):
    bars = []
    with open(path, newline="") as f:
        reader = csv.DictReader(f)
        need = {"ts", "open", "high", "low", "close"}
        if not need.issubset(reader.fieldnames or []):
            raise ValueError(f"csv needs columns {sorted(need)}, got {reader.fieldnames}")
        for n, row in enumerate(reader, start=2):
            b = Bar(int(float(row["ts"])), float(row["open"]), float(row["high"]),
                    float(row["low"]), float(row["close"]), float(row.get("volume") or 0))
            if min(b.open, b.high, b.low, b.close) <= 0 or b.volume < 0:
                raise ValueError(f"line {n}: non-positive price or negative volume")
            if b.high < max(b.open, b.close) or b.low > min(b.open, b.close) or b.high < b.low:
                raise ValueError(f"line {n}: inconsistent OHLC {b}")
            if bars and b.ts <= bars[-1].ts:
                raise ValueError(f"line {n}: ts not strictly increasing (dup/unsorted)")
            bars.append(b)
    if len(bars) < 200: raise ValueError("need >=200 bars")
    return bars

def position_size(equity, entry, stop, p: Params):
    """Risk-based size with hard notional cap (the risk guard)."""
    risk_per_unit = entry - stop
    if risk_per_unit <= 0 or equity <= 0: return 0.0
    qty = equity * p.risk_pct / 100.0 / risk_per_unit
    qty = min(qty, equity * p.max_notional_pct / 100.0 / entry)
    return max(qty, 0.0)

def backtest(bars, p: Params = Params()):
    closes = [b.close for b in bars]
    ef, et = ema_series(closes, p.ema_fast), ema_series(closes, p.ema_trend)
    rsi, atr = rsi_series(closes, p.rsi_period), atr_series(bars, p.atr_period)
    # rolling min of lows over the prior range_lookback bars, excluding current
    range_low, dq = [None]*len(bars), deque()
    for i, b in enumerate(bars):
        while dq and dq[0] < i - p.range_lookback: dq.popleft()
        if i >= p.range_lookback and dq: range_low[i] = bars[dq[0]].low
        while dq and bars[dq[-1]].low >= b.low: dq.pop()
        dq.append(i)
    equity, peak, max_dd, max_dd_pct_peak = p.start_equity, p.start_equity, 0.0, 0.0
    trades, pos, pending, equity_curve, bars_in_pos = [], None, None, [], 0
    slip = p.slippage_bps / 10000.0

    def close_pos(i, exit_price, reason):
        nonlocal equity, pos
        gross = (exit_price - pos["entry"]) * pos["qty"]
        fees = (pos["entry"] + exit_price) * pos["qty"] * p.fee_pct / 100.0
        equity += gross - fees
        risk_amt = pos["qty"] * (pos["entry"] - pos["stop_initial"])
        trades.append({**{k: pos[k] for k in ("signal_i", "entry_i", "entry", "qty", "stop", "stop_initial", "target")},
                       "exit_i": i, "exit": round(exit_price, 2), "reason": reason,
                       "pnl": round(gross - fees, 2), "fees": round(fees, 2),
                       "r_multiple": round((gross - fees) / risk_amt, 4) if risk_amt > 0 else None})
        pos = None

    for i, b in enumerate(bars):
        flat_at_start = pos is None and pending is None
        # --- fill yesterday's signal at this bar's open ---
        if pending is not None:
            entry = b.open * (1 + slip)
            if entry > pending["stop"]:
                qty = position_size(equity, entry, pending["stop"], p)
                if qty > 0:
                    pos = {"signal_i": pending["signal_i"], "entry_i": i, "entry": entry,
                           "qty": qty, "stop": pending["stop"], "stop_initial": pending["stop"],
                           "target": entry + p.target_r * (entry - pending["stop"]),
                           "risk": entry - pending["stop"]}
            pending = None  # filled or invalidated by the gap: never carried further
        # --- manage open position (intrabar, stop checked before target) ---
        if pos is not None:
            bars_in_pos += 1
            if b.open <= pos["stop"]:  # gapped through: fill at open, not the stop
                close_pos(i, b.open * (1 - slip), pos.get("stop_reason", "stop"))
            elif b.low <= pos["stop"]:
                close_pos(i, pos["stop"] * (1 - slip), pos.get("stop_reason", "stop"))
            elif b.high >= pos["target"]:  # gap-up windfall NOT taken: fill at target
                close_pos(i, pos["target"] * (1 - slip), "target")
            elif i - pos["entry_i"] >= p.time_stop_bars:
                close_pos(i, b.close * (1 - slip), "time")
            elif pos["stop"] < pos["entry"] and b.high >= pos["entry"] + p.breakeven_after_r * pos["risk"]:
                pos["stop"], pos["stop_reason"] = pos["entry"], "breakeven"  # applies next bar
        # --- signal: close crosses above EMA20, above EMA100, RSI not hot ---
        # Only if flat at bar start: no same-bar re-entry after an exit.
        if flat_at_start and pos is None and i > 0 and None not in (ef[i], ef[i-1], et[i], rsi[i], atr[i]) \
                and i >= p.range_lookback and i + 1 < len(bars):
            crossed = closes[i-1] <= ef[i-1] and closes[i] > ef[i]
            if crossed and closes[i] > et[i] and rsi[i] < p.rsi_cap:
                stop = range_low[i] - p.stop_buffer_atr * atr[i]  # prior bars only
                if closes[i] > stop:
                    pending = {"signal_i": i, "stop": stop}
        # mark-to-market net of the estimated exit fee
        mark = equity + (((b.close - pos["entry"]) - b.close * p.fee_pct / 100.0) * pos["qty"] if pos else 0.0)
        peak = max(peak, mark)
        if peak - mark > max_dd: max_dd = peak - mark
        if peak > 0: max_dd_pct_peak = max(max_dd_pct_peak, 100.0 * (peak - mark) / peak)
        equity_curve.append(mark)
    if pos is not None:  # close at end, honestly labelled
        close_pos(len(bars) - 1, bars[-1].close * (1 - slip), "end")
    wins = [t for t in trades if t["pnl"] > 0]; losses = [t for t in trades if t["pnl"] <= 0]
    gw, gl = sum(t["pnl"] for t in wins), -sum(t["pnl"] for t in losses)
    rets = [equity_curve[i]/equity_curve[i-1]-1 for i in range(1, len(equity_curve)) if equity_curve[i-1] > 0]
    sd = statistics.pstdev(rets) if len(rets) > 2 else 0.0
    sharpe = statistics.mean(rets)/sd*math.sqrt(24*365) if sd > 0 else 0.0
    rs = [t["r_multiple"] for t in trades if t["r_multiple"] is not None]
    streak = worst_streak = 0
    for t in trades:
        streak = streak + 1 if t["pnl"] <= 0 else 0
        worst_streak = max(worst_streak, streak)
    return {
        "bars": len(bars), "trades": len(trades),
        "win_rate_pct": round(100*len(wins)/len(trades), 2) if trades else 0.0,
        "start_equity": p.start_equity, "end_equity": round(equity, 2),
        "pnl_pct": round(100*(equity/p.start_equity-1), 3),
        "buy_hold_pct": round(100*(closes[-1]/closes[0]-1), 3) if closes else 0.0,
        "profit_factor": round(gw/gl, 3) if gl > 0 else None,
        "expectancy_r": round(statistics.mean(rs), 4) if rs else None,
        "median_r": round(statistics.median(rs), 4) if rs else None,
        "avg_win": round(gw/len(wins), 2) if wins else None,
        "avg_loss": round(-gl/len(losses), 2) if losses else None,
        "max_consecutive_losses": worst_streak,
        "exposure_pct": round(100*bars_in_pos/len(bars), 2) if bars else 0.0,
        "avg_hold_bars": round(statistics.mean([t["exit_i"]-t["entry_i"] for t in trades]), 1) if trades else None,
        "max_drawdown": round(max_dd, 2),
        "max_drawdown_pct_of_start": round(100*max_dd/p.start_equity, 3),
        "max_drawdown_pct_of_peak": round(max_dd_pct_peak, 3),
        "total_fees": round(sum(t["fees"] for t in trades), 2),
        "fee_drag_pct_of_start": round(100*sum(t["fees"] for t in trades)/p.start_equity, 3),
        "sharpe_annualised_hourly": round(sharpe, 3),
        "exits": {r: sum(1 for t in trades if t["reason"] == r)
                  for r in sorted({t["reason"] for t in trades})},
        "trade_log": trades,
    }

def contiguous_quarters(bars, trades):
    """Bucket the full-run trades into 4 contiguous quarters of the sample.
    No parameters are refit per quarter, so this is a stability check across
    time/regimes, not a walk-forward optimisation."""
    q = len(bars) / 4.0
    out = []
    for k in range(4):
        ts = [t for t in trades if k*q <= t["entry_i"] < (k+1)*q]
        out.append({"quarter": k+1, "trades": len(ts),
                    "pnl": round(sum(t["pnl"] for t in ts), 2),
                    "win_rate_pct": round(100*sum(1 for t in ts if t["pnl"] > 0)/len(ts), 2) if ts else None})
    return out

def multi_seed(n_bars=20000, seeds=range(1000, 1020)):
    """Same rules, 20 unseen synthetic seeds: is the headline seed typical?"""
    rows = []
    for seed in seeds:
        r = backtest(synthetic_bars(n_bars, seed=seed))
        rows.append({k: r[k] for k in ("trades", "pnl_pct", "profit_factor",
                                       "max_drawdown_pct_of_peak", "win_rate_pct")})
    def agg(key):
        v = sorted(r[key] for r in rows if r[key] is not None)
        return {"min": v[0], "median": round(statistics.median(v), 3), "max": v[-1]}
    return {"seeds": list(seeds), "bars_each": n_bars,
            "positive_pnl_seeds": sum(1 for r in rows if r["pnl_pct"] > 0),
            "pnl_pct": agg("pnl_pct"), "profit_factor": agg("profit_factor"),
            "max_drawdown_pct_of_peak": agg("max_drawdown_pct_of_peak"),
            "win_rate_pct": agg("win_rate_pct"), "per_seed": rows}

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--csv"); ap.add_argument("--seed", type=int, default=20261226)
    ap.add_argument("--bars", type=int, default=20000)
    ap.add_argument("--out", default="simulator-result.json")
    ap.add_argument("--write-csv")
    a = ap.parse_args()
    bars = load_csv(a.csv) if a.csv else synthetic_bars(a.bars, a.seed)
    if a.write_csv:
        with open(a.write_csv, "w", newline="") as f:
            w = csv.writer(f); w.writerow(["ts", "open", "high", "low", "close", "volume"])
            for b in bars: w.writerow([b.ts, f"{b.open:.2f}", f"{b.high:.2f}", f"{b.low:.2f}", f"{b.close:.2f}", f"{b.volume:.2f}"])
    full = backtest(bars)
    half = len(bars)//2
    result = {
        "warning": "Reference simulator on SYNTHETIC data (seed %d). Not the Bytex engine, not live performance." % a.seed,
        "params": Params().__dict__,
        "full": {k: v for k, v in full.items() if k != "trade_log"},
        "first_half": {k: v for k, v in backtest(bars[:half]).items() if k != "trade_log"},
        "second_half": {k: v for k, v in backtest(bars[half:]).items() if k != "trade_log"},
        "contiguous_quarters": contiguous_quarters(bars, full["trade_log"]),
        "sensitivity": {
            name: {k: backtest(bars, Params(**kw))[k] for k in ("trades", "pnl_pct", "profit_factor", "max_drawdown_pct_of_peak", "expectancy_r")}
            for name, kw in {"ema_fast_15": {"ema_fast": 15}, "ema_fast_25": {"ema_fast": 25},
                             "ema_trend_50": {"ema_trend": 50}, "ema_trend_200": {"ema_trend": 200},
                             "rsi_cap_55": {"rsi_cap": 55.0}, "rsi_cap_60": {"rsi_cap": 60.0},
                             "target_1.5R": {"target_r": 1.5}, "target_2.5R": {"target_r": 2.5},
                             "no_breakeven": {"breakeven_after_r": 99.0},
                             "stop_buffer_0": {"stop_buffer_atr": 0.0},
                             "stop_buffer_1atr": {"stop_buffer_atr": 1.0},
                             "time_stop_60": {"time_stop_bars": 60},
                             "fee_0.05pct": {"fee_pct": 0.05}, "fee_0.20pct": {"fee_pct": 0.20},
                             "slippage_10bps": {"slippage_bps": 10.0},
                             "risk_1pct": {"risk_pct": 1.0}}.items()},
        # Multi-seed only makes sense for synthetic data; on a real CSV it
        # would mix two different datasets into one file.
        "multi_seed_synthetic": None if a.csv else multi_seed(a.bars),
        "trade_log": full["trade_log"],
    }
    with open(a.out, "w") as f: json.dump(result, f, indent=2)
    print(json.dumps({k: result[k] for k in ("warning", "full", "first_half", "second_half", "contiguous_quarters", "sensitivity")}, indent=2))
    if result["multi_seed_synthetic"]:
        m = result["multi_seed_synthetic"]
        print("multi_seed:", json.dumps({k: m[k] for k in m if k != "per_seed"}, indent=2))

if __name__ == "__main__":
    main()
