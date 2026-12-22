"""Synthetic-data backtest. NOT real market data, NOT a live result.

Deterministic regime-switching random walk (seed 20261222), 20,000 hourly-style
bars. Purpose: verify the strategy logic end-to-end (entries, stops, fees,
slippage, next-open fills) before any Bytex engine run on real data.
"""
import json
import random
from dataclasses import asdict

from strategy import Bar, Params, simulate

SEED = 20261222
N = 20_000


def synthetic_bars():
    rng = random.Random(SEED)
    bars, price = [], 50_000.0
    regimes = [(0.0006, 0.004), (0.0, 0.003), (-0.0006, 0.004), (0.0002, 0.008)]
    for i in range(N):
        drift, vol = regimes[(i // 2000) % len(regimes)]
        open_ = price
        close = open_ * (1 + drift + rng.gauss(0, vol))
        high = max(open_, close) * (1 + abs(rng.gauss(0, vol / 2)))
        low = min(open_, close) * (1 - abs(rng.gauss(0, vol / 2)))
        bars.append(Bar(open_, high, low, close, volume=rng.uniform(10, 100)))
        price = close
    return bars


def synthetic_bars_4h():
    """Aggregate the 20,000 synthetic 1h-style bars into 5,000 4h-style bars.
    The strategy is specified for 4h bars: on 1h bars the assumed 0.1% fee +
    0.05% slippage per side dominates the average bar range (see README)."""
    raw = synthetic_bars()
    return [Bar(raw[i].open, max(b.high for b in raw[i:i+4]),
                min(b.low for b in raw[i:i+4]), raw[i+3].close,
                sum(b.volume for b in raw[i:i+4]))
            for i in range(0, len(raw) - 3, 4)]


if __name__ == "__main__":
    p = Params()
    bars = synthetic_bars_4h()
    result = simulate(bars, p)
    neighbourhood = {}
    for label, kw in [("entry_ibs=0.10", {"entry_ibs": 0.10}),
                      ("entry_ibs=0.30", {"entry_ibs": 0.30}),
                      ("trend_period=30", {"trend_period": 30}),
                      ("trend_period=80", {"trend_period": 80}),
                      ("max_hold_bars=5", {"max_hold_bars": 5})]:
        r = simulate(bars, Params(**{**asdict(p), **kw}))
        neighbourhood[label] = {k: r[k] for k in
            ("end_equity_marked", "closed_trades", "win_rate_closed", "profit_factor_closed")}
    trades = result.pop("trades")
    out = {
        "data": "SYNTHETIC regime-switching random walk - not market data, not live trading",
        "seed": SEED, "bars_1h_generated": N, "bars_4h_aggregated": len(bars), "params": asdict(p),
        "fill_model": "signal at bar close, fill at next bar open; stop checked intrabar before close-exit",
        **result,
        "neighbourhood": neighbourhood,
        "first_3_trades": trades[:3],
    }
    print(json.dumps(out, indent=2))
    with open("results-synthetic.json", "w") as f:
        json.dump(out, f, indent=2)
