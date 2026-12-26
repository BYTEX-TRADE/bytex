#!/usr/bin/env python3
"""Independent cross-check of the Node reference backtest.

Re-implements the strategy from the written rules (batch formulas, no shared
code with src/) over data.csv and compares trade count, final equity and the
first/last trades against result.json. Run after `node src/cli.mjs`.
"""
import csv
import json
import math
import pathlib
import statistics
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent

bars = []
with open(ROOT / "data.csv") as fh:
    for row in csv.DictReader(fh):
        bars.append({k: float(row[k]) for k in ("open", "high", "low", "close", "volume")})

typical = [(b["high"] + b["low"] + b["close"]) / 3 for b in bars]


def ema_series(values, period):
    alpha = 2 / (period + 1)
    out, cur = [], None
    for v in values:
        cur = v if cur is None else alpha * v + (1 - alpha) * cur
        out.append(cur)
    return out


def atr_series(period):
    out, cur, prev_close = [], 0.0, None
    for i, b in enumerate(bars):
        tr = b["high"] - b["low"]
        if prev_close is not None:
            tr = max(tr, abs(b["high"] - prev_close), abs(b["low"] - prev_close))
        prev_close = b["close"]
        cur += (tr - cur) / min(i + 1, period)
        out.append(cur)
    return out


bb_mid, bb_up, bb_lo = [], [], []
for i in range(len(bars)):
    window = typical[max(0, i - 19): i + 1]
    mean = statistics.fmean(window)
    sd = statistics.pstdev(window)
    bb_mid.append(mean); bb_up.append(mean + 2 * sd); bb_lo.append(mean - 2 * sd)

kc_mid = ema_series(typical, 20)
kc_atr = atr_series(10)
kc_up = [m + 1.5 * a for m, a in zip(kc_mid, kc_atr)]
kc_lo = [m - 1.5 * a for m, a in zip(kc_mid, kc_atr)]
atr14 = atr_series(14)
trend = ema_series([b["close"] for b in bars], 50)

# Wilder ADX +DI/-DI (batch seeding, same textbook definition)
plus_di = [0.0] * len(bars)
minus_di = [0.0] * len(bars)
s_tr = s_plus = s_minus = 0.0
for i in range(1, len(bars)):
    up = bars[i]["high"] - bars[i - 1]["high"]
    down = bars[i - 1]["low"] - bars[i]["low"]
    plus_dm = up if up > down and up > 0 else 0.0
    minus_dm = down if down > up and down > 0 else 0.0
    tr = max(bars[i]["high"] - bars[i]["low"],
             abs(bars[i]["high"] - bars[i - 1]["close"]),
             abs(bars[i]["low"] - bars[i - 1]["close"]))
    if i <= 14:
        s_tr += tr; s_plus += plus_dm; s_minus += minus_dm
    else:
        s_tr += tr - s_tr / 14; s_plus += plus_dm - s_plus / 14; s_minus += minus_dm - s_minus / 14
    if i >= 14 and s_tr:
        plus_di[i] = s_plus / s_tr * 100
        minus_di[i] = s_minus / s_tr * 100

equity, fee = 100000.0, 0.001
position, pending, cooldown_until = None, None, -1
armed, streak, trades = False, 0, []

for i, bar in enumerate(bars):
    if pending is not None and position is None:
        entry, stop = bar["open"], pending
        risk = entry - stop
        if risk > 0:
            qty = min(equity * 0.01 / risk, equity * 0.25 / entry)
            position = dict(entry_index=i, entry=entry, qty=qty, stop=stop,
                            target=entry + 2 * risk, risk=risk, trailed=False,
                            entry_fee=entry * qty * fee)
            armed, streak = False, 0
        pending = None

    if position is not None:
        held = i - position["entry_index"]
        exit_price = reason = None
        if bar["low"] <= position["stop"]:
            exit_price = position["stop"]
            reason = "breakeven-stop" if position["trailed"] else "stop"
        elif bar["high"] >= position["target"]:
            exit_price, reason = position["target"], "target"
        elif held >= 240:
            exit_price, reason = bar["close"], "time-stop"
        if exit_price is not None:
            pnl = (exit_price - position["entry"]) * position["qty"] \
                - position["entry_fee"] - exit_price * position["qty"] * fee
            equity += pnl
            trades.append((position["entry_index"], i, reason, round(pnl, 6)))
            if pnl < 0:
                cooldown_until = i + 30
            position = None
        elif not position["trailed"] and bar["high"] >= position["entry"] + position["risk"]:
            position["stop"] = position["entry"]
            position["trailed"] = True

    squeeze = i >= 19 and bb_up[i] < kc_up[i] and bb_lo[i] > kc_lo[i]
    streak = streak + 1 if squeeze else 0
    if streak >= 3:
        armed = True
    release = i > 0 and bars[i - 1]["close"] <= bb_up[i - 1] and bar["close"] > bb_up[i]
    trend_ok = plus_di[i] > minus_di[i] and bar["close"] > trend[i]
    initialized = i >= 49  # EMA(50) is the longest warm-up; ADX needs 27
    if initialized and armed and release and trend_ok \
            and position is None and pending is None and i > cooldown_until and i + 1 < len(bars):
        pending = bb_lo[i] - 0.5 * atr14[i]

if position is not None:
    last = bars[-1]["close"]
    pnl = (last - position["entry"]) * position["qty"] - position["entry_fee"] - last * position["qty"] * fee
    equity += pnl
    trades.append((position["entry_index"], len(bars) - 1, "end-of-data", round(pnl, 6)))

result = json.loads((ROOT / "result.json").read_text())
expected = result["metrics"]
ok = True
checks = [
    ("trades", len(trades), expected["trades"]),
    ("finalEquity", round(equity, 4), round(expected["finalEquity"], 4)),
]
for name, mine, theirs in checks:
    match = math.isclose(mine, theirs, rel_tol=0, abs_tol=0.01)
    ok &= match
    print(f"{name}: python={mine} node={theirs} {'OK' if match else 'MISMATCH'}")
first, last = trades[0], trades[-1]
node_first, node_last = result["trades"][0], result["trades"][-1]
for label, mine, theirs in [("first trade", first, (node_first["entryIndex"], node_first["exitIndex"], node_first["reason"], node_first["pnl"])),
                            ("last trade", last, (node_last["entryIndex"], node_last["exitIndex"], node_last["reason"], node_last["pnl"]))]:
    match = mine[:3] == theirs[:3] and math.isclose(mine[3], theirs[3], abs_tol=0.01)
    ok &= match
    print(f"{label}: python={mine} node={theirs} {'OK' if match else 'MISMATCH'}")
sys.exit(0 if ok else 1)
