"""Deterministic synthetic BTCUSDT 1-minute bars for this submission.

Regimes alternate so a trend filter has something to filter: a drift block,
a chop block, a sell-off block, then drift again. Same seed, same file.

    python3 gen_bars.py bars.csv
"""
import csv, random, sys

SEED = 20261221
BARS = 6000
START_MS = 1760025660000  # 2025-10-09T16:01:00Z, so the series ends exactly at 20:00 UTC
PRICE = 30000.0

def regime(i):
    block = (i // 600) % 4
    return {0: (0.00035, 0.0009), 1: (0.0, 0.0007), 2: (-0.00030, 0.0013), 3: (0.00028, 0.0008)}[block]

def main(path):
    rng = random.Random(SEED)
    price = PRICE
    rows = []
    for i in range(BARS):
        drift, vol = regime(i)
        step = rng.gauss(drift, vol)
        open_ = price
        close = max(1.0, open_ * (1.0 + step))
        wick = abs(rng.gauss(0, vol * 0.6))
        high = max(open_, close) * (1.0 + wick)
        low = min(open_, close) * (1.0 - wick)
        volume = round(rng.lognormvariate(0.0, 0.5), 5)
        rows.append((START_MS + i * 60_000,
                     f"{open_:.2f}", f"{high:.2f}", f"{low:.2f}", f"{close:.2f}", f"{volume:.5f}"))
        price = close
    with open(path, "w", newline="") as f:
        w = csv.writer(f)
        w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        w.writerows(rows)
    print(f"wrote {len(rows)} bars to {path}, seed {SEED}")

if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "bars.csv")
