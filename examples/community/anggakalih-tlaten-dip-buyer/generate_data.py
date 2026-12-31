#!/usr/bin/env python3
"""Deterministic synthetic hourly BTCUSDT bars for the Tlaten Dip Buyer backtest.

No market data, no subscription: a seeded regime-switching random walk with an
upward drift, periodic pullbacks and volatility clustering, so the dip-buying
rules actually get exercised. Same seed -> byte-identical CSV on any machine
(Python's Mersenne Twister and round-half-even formatting are stable).

Usage: python3 generate_data.py [output.csv]
Seed: 20261231, bars: 6000 hourly bars starting 2026-01-01T00:00:00Z,
start price 50000 USDT.
"""
import csv
import math
import random
import sys

SEED = 20261231
BARS = 6000
START_MS = 1767225600000  # 2026-01-01T00:00:00Z
HOUR_MS = 3600000
START_PRICE = 50000.0


def main() -> None:
    out = sys.argv[1] if len(sys.argv) > 1 else "bars.csv"
    rng = random.Random(SEED)
    price = START_PRICE
    vol = 0.0022
    rows = []
    for i in range(BARS):
        # Slow cycle: ~10-day waves create the pullbacks the strategy buys.
        cycle = math.sin(i / 480.0 * 2 * math.pi)
        drift = 0.00015 + 0.00025 * math.cos(i / 480.0 * 2 * math.pi)
        # Volatility clustering.
        vol = max(0.0008, min(0.006, vol * 0.97 + abs(rng.gauss(0, 0.0006))))
        shock = rng.gauss(0, vol)
        # Mean reversion toward the rising trend line (Ornstein-Uhlenbeck pull):
        # dips below trend tend to recover, which is the regime this strategy
        # is built for. kappa = 0.02/hour.
        trend_price = START_PRICE * math.exp(0.00015 * i)
        shock += -0.02 * math.log(price / trend_price)
        # Occasional sharp dip days inside the uptrend.
        if rng.random() < 0.004:
            shock -= rng.uniform(0.008, 0.02)
        open_ = price
        close = price * math.exp(drift + shock)
        high = max(open_, close) * (1 + abs(rng.gauss(0, vol * 0.6)))
        low = min(open_, close) * (1 - abs(rng.gauss(0, vol * 0.6)))
        volume = round(rng.uniform(50, 500) * (1 + abs(shock) * 40), 6)
        rows.append([
            START_MS + i * HOUR_MS,
            f"{open_:.2f}", f"{high:.2f}", f"{low:.2f}", f"{close:.2f}",
            f"{volume:.6f}",
        ])
        price = close
    with open(out, "w", newline="") as f:
        w = csv.writer(f)
        w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        w.writerows(rows)
    print(f"wrote {len(rows)} bars seed={SEED} to {out}")


if __name__ == "__main__":
    main()
