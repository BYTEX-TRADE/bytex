#!/usr/bin/env python3
"""Generate the SYNTHETIC hourly bars used for the Engine backtest catalog.

Same seeded regime-switching random walk as sim.py (seed 20261224,
20,000 hourly bars, start price 100,000). This is generated data, not
market data: it proves the strategy document runs in the Engine and
respects its sizing/exit rules. It is not evidence of market returns.

Usage:
    python3 generate_bars.py [output.csv]

Then, from the Bytex repo root:
    dotnet run --project src/Bytex.Cli -- catalog add-instrument \
      --path ./catalog \
      --file examples/community/charry99-ema-reclaim/instrument.json
    dotnet run --project src/Bytex.Cli -- catalog import-csv \
      --path ./catalog --file bars.csv --kind bars \
      --instrument bx-market:v2/SIM/BTCUSDT \
      --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider \
      --timestamp-format unix_ms
"""
import csv
import random
import sys

from sim import gen_bars

SEED = 20261224
BARS = 20000
START_MS = 1704067200000  # 2024-01-01T00:00:00Z
HOUR_MS = 3600000


def main():
    out = sys.argv[1] if len(sys.argv) > 1 else "bars.csv"
    bars = gen_bars(seed=SEED, n=BARS)
    rng = random.Random(SEED + 1)  # volume only, independent stream
    with open(out, "w", newline="") as f:
        w = csv.writer(f)
        w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for i, (o, h, l, c) in enumerate(bars):
            volume = round(1.0 + rng.random() * 10.0, 5)
            w.writerow([
                START_MS + i * HOUR_MS,
                f"{o:.2f}", f"{h:.2f}", f"{l:.2f}", f"{c:.2f}",
                f"{volume:.5f}",
            ])
    print(f"wrote {len(bars)} synthetic hourly bars to {out} "
          f"(seed {SEED}, from 2024-01-01T00:00:00Z)")


if __name__ == "__main__":
    main()
