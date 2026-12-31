#!/usr/bin/env python3
"""Generate the exact synthetic dataset behind result.json.

Regime-switching geometric random walk, seed 20261227, 20,000 hourly
bars starting at unix_ms 1700000000000, start price 50000.00, volume 1.
Prices are written rounded to 2 decimals, which is the form imported
into the engine catalog on 27 Dec 2026.

Usage: python3 generate_dataset.py [output.csv]   (default bars-60m.csv)
Expected sha256 of the output:
0adfa917856f92d2ce459d17dfe74b8ca6294c6e2f3bc7b1f0c2ac3aef044730
Synthetic data only. No profit claim.
"""
import math
import random
import sys

SEED = 20261227
BARS = 20000
START_MS = 1700000000000
STEP_MS = 3600000


def generate_bars(n=BARS, seed=SEED):
    rng = random.Random(seed)
    price = 50000.0
    bars = []
    regime_len = 0
    drift = 0.0
    vol = 0.004
    for _ in range(n):
        if regime_len <= 0:
            regime_len = rng.randint(400, 1200)
            drift = rng.choice([-0.00035, -0.0001, 0.0, 0.00015, 0.0004])
            vol = rng.choice([0.0025, 0.004, 0.007])
        regime_len -= 1
        open_ = price
        close = open_ * math.exp(drift + rng.gauss(0.0, vol))
        high = max(open_, close) * (1.0 + abs(rng.gauss(0.0, vol * 0.35)))
        low = min(open_, close) * (1.0 - abs(rng.gauss(0.0, vol * 0.35)))
        bars.append((open_, high, low, close))
        price = close
    return bars


def main():
    out = sys.argv[1] if len(sys.argv) > 1 else "bars-60m.csv"
    # CRLF line endings match the file imported on 27 Dec 2026 exactly.
    with open(out, "w", newline="") as f:
        f.write("timestamp,open,high,low,close,volume\r\n")
        for i, (o, h, l, c) in enumerate(generate_bars()):
            f.write(f"{START_MS + i * STEP_MS},{o:.2f},{h:.2f},{l:.2f},{c:.2f},1\r\n")
    print(f"wrote {BARS} bars to {out}")


if __name__ == "__main__":
    main()
