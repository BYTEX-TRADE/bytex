#!/usr/bin/env python3
"""Independent reference check for triple-EMA trend pullback.

Deterministic synthetic 4h bars (seeded regime-switching random walk).
This is NOT Bytex engine output and NOT evidence of real-market profit.
Rules: long only; entry when EMA26>EMA50 and EMA12 crosses above EMA26;
exit on EMA12 cross below EMA26, -2% stop, +4% target, or 48 bars held.
Sizing 25% of balance notional; fee 0.1% each side. Start 100,000 USDT.
"""
import json, random, statistics

SEED, BARS, START = 20261218, 6000, 100_000.0
FEE = 0.001

rng = random.Random(SEED)
price, closes = 50_000.0, []
drift = 0.0
for i in range(BARS):
    if i % 400 == 0:
        drift = rng.choice([-0.0012, -0.0004, 0.0, 0.0006, 0.0014])
    price *= 1 + drift + rng.gauss(0, 0.006)
    closes.append(price)

def ema_series(values, period):
    k = 2 / (period + 1)
    out, cur = [], None
    for v in values:
        cur = v if cur is None else v * k + cur * (1 - k)
        out.append(cur)
    return out

fast, med, slow = ema_series(closes, 12), ema_series(closes, 26), ema_series(closes, 50)

balance, peak, max_dd = START, START, 0.0
pos = None  # (entry_price, qty, entry_bar, notional)
trades, wins, fees = 0, 0, 0.0
equity = []

for i in range(60, BARS):
    px = closes[i]
    if pos is None:
        if med[i] > slow[i] and fast[i - 1] <= med[i - 1] and fast[i] > med[i]:
            notional = balance * 0.25
            fee = notional * FEE
            fees += fee
            balance -= fee
            pos = (px, notional / px, i, notional)
    else:
        entry, qty, entry_bar, notional = pos
        change = px / entry - 1
        if (fast[i - 1] >= med[i - 1] and fast[i] < med[i]) or change <= -0.02 \
                or change >= 0.04 or i - entry_bar >= 48:
            proceeds = qty * px
            fee = proceeds * FEE
            fees += fee
            pnl = proceeds - fee - notional
            balance += pnl
            trades += 1
            wins += pnl > 0
            pos = None
    mark = balance if pos is None else balance + pos[1] * px - pos[3]
    equity.append(mark)
    peak = max(peak, mark)
    max_dd = max(max_dd, peak - mark)

result = {
    "kind": "independent-python-reference (not engine output)",
    "data": {"bars": BARS, "timeframe": "4h synthetic", "seed": SEED,
             "startPrice": 50000, "generator": "regime-switching random walk"},
    "startingBalanceUSDT": START,
    "endingBalanceUSDT": round(balance, 2),
    "totalPnlUSDT": round(balance - START, 2),
    "closedTrades": trades,
    "winRatePct": round(100 * wins / trades, 1) if trades else None,
    "feesUSDT": round(fees, 2),
    "maxDrawdownUSDT": round(max_dd, 2),
    "openPositionAtEnd": pos is not None,
}
print(json.dumps(result, indent=2))
with open("reference-result.json", "w") as f:
    json.dump(result, f, indent=2)
