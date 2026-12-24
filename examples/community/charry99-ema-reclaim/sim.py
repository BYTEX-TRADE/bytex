#!/usr/bin/env python3
"""Deterministic synthetic simulator for the EMA reclaim strategy document.

Implements exactly the strategy.json core graph: EMA(24) crosses above
EMA(96) -> buy with 20% of free balance; EMA(24) crosses below EMA(96)
-> close. One position at a time, long only, evaluated on bar close,
filled at next bar open (no lookahead). Fees 0.10% per side and
slippage 0.05% per side are charged on every fill.

Data is SYNTHETIC (seeded regime-switching random walk). Results prove
the logic runs and respects its rules; they are not market evidence and
must not be quoted as expected returns.
"""
import json, math, random, statistics, sys

FEE = 0.0010
SLIP = 0.0005
SIZE = 0.20
FAST, SLOW = 24, 96

def gen_bars(seed=20261224, n=20000, start=100000.0):
    rng = random.Random(seed)
    price, bars, regime, left = start, [], 0, 0
    drifts = [0.00012, -0.00010, 0.0, 0.00025]
    vols = [0.004, 0.005, 0.002, 0.009]
    for i in range(n):
        if left <= 0:
            regime = rng.randrange(4); left = rng.randrange(200, 900)
        left -= 1
        shock = rng.gauss(drifts[regime], vols[regime])
        o = price; c = price * math.exp(shock)
        h = max(o, c) * (1 + abs(rng.gauss(0, vols[regime] / 2)))
        l = min(o, c) * (1 - abs(rng.gauss(0, vols[regime] / 2)))
        bars.append((o, h, l, c)); price = c
    return bars

def ema_series(values, period):
    k = 2 / (period + 1); out = [None] * len(values); e = None
    for i, v in enumerate(values):
        e = v if e is None else v * k + e * (1 - k)
        if i >= period - 1: out[i] = e
    return out

def run(bars, start_cash=100000.0):
    closes = [b[3] for b in bars]
    fast, slow = ema_series(closes, FAST), ema_series(closes, SLOW)
    cash, qty, entry_cost, trades, equity = start_cash, 0.0, 0.0, [], []
    pending = None
    for i, (o, h, l, c) in enumerate(bars):
        if pending == "buy" and qty == 0:
            spend = cash * SIZE
            fill = o * (1 + SLIP); qty = spend * (1 - FEE) / fill
            entry_cost = spend; cash -= spend; pending = None
            trades.append({"bar": i, "side": "buy", "price": round(fill, 2), "qty": round(qty, 8)})
        elif pending == "sell" and qty > 0:
            fill = o * (1 - SLIP); proceeds = qty * fill * (1 - FEE)
            cash += proceeds
            trades.append({"bar": i, "side": "sell", "price": round(fill, 2),
                           "pnl": round(proceeds - entry_cost, 2)})
            qty = 0.0; pending = None
        equity.append(cash + qty * c)
        if i > 0 and fast[i] and slow[i] and fast[i-1] and slow[i-1]:
            if qty == 0 and fast[i-1] <= slow[i-1] and fast[i] > slow[i]:
                pending = "buy"
            elif qty > 0 and fast[i-1] >= slow[i-1] and fast[i] < slow[i]:
                pending = "sell"
    if qty > 0:  # mark open position at last close, net of exit costs
        cash += qty * closes[-1] * (1 - SLIP) * (1 - FEE); qty = 0.0
    sells = [t for t in trades if t["side"] == "sell"]
    wins = [t for t in sells if t["pnl"] > 0]
    peak, maxdd = equity[0], 0.0
    for e in equity:
        peak = max(peak, e); maxdd = max(maxdd, (peak - e) / peak)
    gross_win = sum(t["pnl"] for t in wins)
    gross_loss = -sum(t["pnl"] for t in sells if t["pnl"] <= 0)
    return {
        "data": "SYNTHETIC seeded regime-switching random walk, not market data",
        "bars": len(bars), "start_usdt": start_cash, "end_usdt": round(cash, 2),
        "pnl_pct": round((cash / start_cash - 1) * 100, 3),
        "buy_hold_pct": round((closes[-1] / closes[0] - 1) * 100, 3),
        "closed_trades": len(sells),
        "win_rate_pct": round(100 * len(wins) / len(sells), 1) if sells else None,
        "profit_factor": round(gross_win / gross_loss, 3) if gross_loss else None,
        "max_drawdown_pct": round(maxdd * 100, 3),
        "fees_slippage_model": "0.10% fee + 0.05% slippage per side, next-open fills",
    }

if __name__ == "__main__":
    seeds = [20261224, 7, 42, 1234, 999, 31337, 555, 2026]
    results = {str(s): run(gen_bars(seed=s)) for s in seeds}
    print(json.dumps(results, indent=2))
    with open("sim-results.json", "w") as f: json.dump(results, f, indent=2)
