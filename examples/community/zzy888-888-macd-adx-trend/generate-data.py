"""Generate the synthetic 1h BTCUSDT bars used for the backtest in this folder.

Deterministic regime-switching random walk, seed 20261227, 20,000 hourly bars
starting 2025-01-01T00:00:00Z at 50,000. Synthetic data only: it checks the
document runs and the risk rules behave; it is not market data and the result
is not a profit claim.

Usage:
  python3 generate-data.py btcusdt-1h-synthetic.csv
  dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
  dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
    --file btcusdt-1h-synthetic.csv --kind bars \
    --instrument bx-market:v2/SIM/BTCUSDT \
    --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider \
    --timestamp-format unix_ms
"""
import csv, math, random, sys

def gen_bars(n=20000, seed=20261227, start=50000.0):
    rng = random.Random(seed)
    bars, price = [], start
    regimes = [(0.0006, 0.004), (-0.0006, 0.005), (0.0, 0.0025), (0.0002, 0.008)]
    drift, vol = regimes[0]
    for i in range(n):
        if i % 2000 == 0:
            drift, vol = regimes[(i // 2000) % len(regimes)]
        shock = rng.gauss(drift, vol)
        o = price
        c = price * math.exp(shock)
        h = max(o, c) * (1 + abs(rng.gauss(0, vol / 2)))
        l = min(o, c) * (1 - abs(rng.gauss(0, vol / 2)))
        bars.append((o, h, l, c))
        price = c
    return bars

if __name__ == "__main__":
    out = sys.argv[1] if len(sys.argv) > 1 else "btcusdt-1h-synthetic.csv"
    start_ms = 1735689600000  # 2025-01-01T00:00:00Z
    with open(out, "w", newline="") as f:
        w = csv.writer(f)
        w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for i, (o, h, l, c) in enumerate(gen_bars()):
            w.writerow([start_ms + (i + 1) * 3600000,
                        f"{o:.2f}", f"{h:.2f}", f"{l:.2f}", f"{c:.2f}", "10"])
    print(f"wrote 20000 bars to {out}")
