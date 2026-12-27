#!/usr/bin/env python3
"""Independent simulation of the Trend dip reclaim rules (not the Bytex engine).

Purpose: prove the entry/exit logic actually fires and behaves sanely on a
deterministic seeded series before the engine backtest is run for the PR.
Rules mirror strategy.json: long only, close > EMA(200), EMA slope(30) > 0,
RSI(14) < 58, z-score(120) of close crossing back above -1; stop at
60-bar range low - 0.5*ATR(14), target 1.8R, breakeven after 1R,
240-bar time stop, 0.5% risk sizing, 0.05% fee per side.
"""
import json, math, random, statistics

SEED = 20261227
BARS = 20000
START_BALANCE = 100000.0
FEE = 0.0005

rng = random.Random(SEED)
closes, highs, lows = [], [], []
price = 50000.0
for i in range(BARS):
    regime = (i // 4000) % 3  # uptrend, range, downtrend blocks
    drift = [0.00012, 0.0, -0.00010][regime]
    shock = rng.gauss(0, 0.0016)
    # occasional dip inside uptrends so the reclaim trigger can fire
    if regime == 0 and rng.random() < 0.004:
        shock -= rng.uniform(0.004, 0.010)
    open_ = price
    price = max(1000.0, price * math.exp(drift + shock))
    closes.append(price)
    highs.append(max(open_, price) * (1 + abs(rng.gauss(0, 0.0004))))
    lows.append(min(open_, price) * (1 - abs(rng.gauss(0, 0.0004))))

def ema_series(values, period):
    k = 2 / (period + 1)
    out, cur = [], None
    for v in values:
        cur = v if cur is None else v * k + cur * (1 - k)
        out.append(cur)
    return out

def rsi_series(values, period=14):
    out = [50.0] * len(values)
    gains = losses = 0.0
    for i in range(1, len(values)):
        d = values[i] - values[i - 1]
        g, l = max(d, 0.0), max(-d, 0.0)
        if i <= period:
            gains += g / period; losses += l / period
        else:
            gains = (gains * (period - 1) + g) / period
            losses = (losses * (period - 1) + l) / period
        out[i] = 100.0 if losses == 0 else 100 - 100 / (1 + gains / losses)
    return out

def atr_series(h, l, c, period=14):
    out, cur = [], None
    for i in range(len(c)):
        tr = h[i] - l[i] if i == 0 else max(h[i] - l[i], abs(h[i] - c[i-1]), abs(l[i] - c[i-1]))
        cur = tr if cur is None else (cur * (period - 1) + tr) / period
        out.append(cur)
    return out

ema = ema_series(closes, 200)
rsi = rsi_series(closes)
atr = atr_series(highs, lows, closes)

balance = START_BALANCE
peak = balance
max_dd = 0.0
trades = []
pos = None
prev_z = None
for i in range(BARS):
    if i >= 120:
        window = closes[i - 119:i + 1]
        sd = statistics.pstdev(window)
        z = (closes[i] - statistics.mean(window)) / sd if sd > 0 else 0.0
    else:
        z = None
    if pos is None and z is not None and prev_z is not None and i >= 220:
        reclaim = prev_z <= -1.0 < z
        slope = (ema[i] - ema[i - 30]) / ema[i - 30] * 100
        if reclaim and closes[i] > ema[i] and slope > 0 and rsi[i] < 58:
            range_low = min(lows[i - 60:i])
            stop = range_low - 0.5 * atr[i]
            risk_dist = closes[i] - stop
            if risk_dist > 0:
                qty = min((balance * 0.005) / risk_dist, (balance * 0.25) / closes[i])
                pos = {"entry_i": i, "entry": closes[i], "qty": qty, "stop": stop,
                       "target": closes[i] + 1.8 * risk_dist, "risk_dist": risk_dist,
                       "be_done": False}
                balance -= qty * closes[i] * FEE
    elif pos is not None:
        exit_price, reason = None, None
        if not pos["be_done"] and highs[i] >= pos["entry"] + pos["risk_dist"]:
            pos["stop"] = max(pos["stop"], pos["entry"])
            pos["be_done"] = True
        if lows[i] <= pos["stop"]:
            exit_price, reason = pos["stop"], "stop"
        elif highs[i] >= pos["target"]:
            exit_price, reason = pos["target"], "target"
        elif i - pos["entry_i"] >= 240:
            exit_price, reason = closes[i], "time"
        if exit_price is not None:
            pnl = pos["qty"] * (exit_price - pos["entry"]) - pos["qty"] * exit_price * FEE
            balance += pnl
            trades.append({"entry_bar": pos["entry_i"], "exit_bar": i, "reason": reason,
                           "entry": round(pos["entry"], 2), "exit": round(exit_price, 2),
                           "pnl_usdt": round(pnl, 2)})
            pos = None
    peak = max(peak, balance)
    max_dd = max(max_dd, peak - balance)
    prev_z = z

wins = [t for t in trades if t["pnl_usdt"] > 0]
result = {
    "note": "Independent Python simulation of the strategy rules on seeded synthetic data. NOT a Bytex engine result; the engine result.json for the PR still has to be produced with the commands in README.md.",
    "seed": SEED, "bars": BARS, "starting_balance_usdt": START_BALANCE,
    "ending_balance_usdt": round(balance, 2),
    "net_pnl_usdt": round(balance - START_BALANCE, 2),
    "trades": len(trades), "wins": len(wins),
    "win_rate_pct": round(100 * len(wins) / len(trades), 1) if trades else None,
    "max_drawdown_usdt": round(max_dd, 2),
    "exit_reasons": {r: sum(1 for t in trades if t["reason"] == r) for r in ("stop", "target", "time")},
    "open_position_at_end": pos is not None,
    "first_trades": trades[:5],
}
print(json.dumps(result, indent=2))
with open("simulation-result.json", "w") as f:
    json.dump(result, f, indent=2)
