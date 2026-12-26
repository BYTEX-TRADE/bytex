#!/usr/bin/env python3
"""Deterministic local simulator for the trend-pullback-reclaim strategy.

This is NOT the Bytex engine. It implements the same entry/exit rules as
strategy.json on synthetic hourly bars so the logic can be checked anywhere
with only Python 3. Engine validation/backtest commands are in README.md.
Synthetic data: seeded regime-switching random walk, labelled synthetic.
"""
import json, math, random, statistics

SEED = 20261226
BARS = 20000
START_BALANCE = 100000.0
SIZE_PCT, STOP_PCT, TARGET_PCT, TIME_STOP = 20.0, 2.0, 4.0, 120
FAST, SLOW, RSI_P, RSI_CAP, FEE = 20, 100, 14, 65.0, 0.001

def gen_bars():
    rng = random.Random(SEED)
    price, bars = 60000.0, []
    regimes = [(0.0006, 0.004), (-0.0001, 0.003), (-0.0006, 0.005), (0.0002, 0.002)]
    for i in range(BARS):
        drift, vol = regimes[(i // 2000) % len(regimes)]
        o = price
        c = o * math.exp(rng.gauss(drift, vol))
        h = max(o, c) * (1 + abs(rng.gauss(0, vol / 2)))
        l = min(o, c) * (1 - abs(rng.gauss(0, vol / 2)))
        bars.append((o, h, l, c)); price = c
    return bars

def ema_series(closes, period):
    k, out, e = 2 / (period + 1), [], None
    for c in closes:
        e = c if e is None else c * k + e * (1 - k)
        out.append(e)
    return out

def rsi_series(closes, period):
    out, gains, losses = [50.0] * len(closes), [], []
    for i in range(1, len(closes)):
        d = closes[i] - closes[i - 1]
        gains.append(max(d, 0.0)); losses.append(max(-d, 0.0))
        if i >= period:
            g = statistics.fmean(gains[-period:]); l = statistics.fmean(losses[-period:])
            out[i] = 100.0 if l == 0 else 100 - 100 / (1 + g / l)
    return out

def run():
    bars = gen_bars(); closes = [b[3] for b in bars]
    fast, slow, rsi = ema_series(closes, FAST), ema_series(closes, SLOW), rsi_series(closes, RSI_P)
    cash, pos, trades, equity, peak, max_dd = START_BALANCE, None, [], [], START_BALANCE, 0.0
    for i in range(1, BARS):
        o, h, l, c = bars[i]
        if pos:
            exit_price = reason = None
            if l <= pos["stop"]: exit_price, reason = pos["stop"], "stop"
            elif h >= pos["target"]: exit_price, reason = pos["target"], "target"
            elif i - pos["bar"] >= TIME_STOP: exit_price, reason = c, "time"
            if exit_price:
                proceeds = pos["qty"] * exit_price * (1 - FEE)
                cash += proceeds
                trades.append({"entry_bar": pos["bar"], "exit_bar": i, "entry": round(pos["entry"], 2),
                               "exit": round(exit_price, 2), "reason": reason,
                               "pnl_usdt": round(proceeds - pos["cost"], 2)})
                pos = None
        if pos is None and i > SLOW:
            reclaim = closes[i - 1] <= fast[i - 1] and c > fast[i]
            if c > slow[i] and reclaim and rsi[i] < RSI_CAP:
                spend = cash * SIZE_PCT / 100
                qty = spend * (1 - FEE) / c
                cash -= spend
                pos = {"bar": i, "entry": c, "qty": qty, "cost": spend,
                       "stop": c * (1 - STOP_PCT / 100), "target": c * (1 + TARGET_PCT / 100)}
        eq = cash + (pos["qty"] * c if pos else 0.0)
        equity.append(eq); peak = max(peak, eq); max_dd = max(max_dd, peak - eq)
    wins = [t for t in trades if t["pnl_usdt"] > 0]
    result = {
        "simulator": "sim.py (local Python, NOT the Bytex engine)",
        "data": f"synthetic hourly bars, seed {SEED}, {BARS} bars, regime-switching random walk",
        "starting_balance_usdt": START_BALANCE,
        "ending_equity_usdt": round(equity[-1], 2),
        "net_pnl_usdt": round(equity[-1] - START_BALANCE, 2),
        "closed_trades": len(trades), "wins": len(wins),
        "win_rate_pct": round(100 * len(wins) / len(trades), 1) if trades else 0,
        "max_drawdown_usdt": round(max_dd, 2),
        "open_position_at_end": pos is not None,
        "fees": "0.1% per side", "trades": trades,
    }
    print(json.dumps({k: v for k, v in result.items() if k != "trades"}, indent=2))
    with open("sim-result.json", "w") as f: json.dump(result, f, indent=2)
    return result

if __name__ == "__main__":
    run()
