"""Backtest runner for the Keltner release example.

Usage:
    python3 backtest.py                 # deterministic synthetic data
    python3 backtest.py candles.csv     # your own OHLC CSV

CSV format (header required): open,high,low,close
One row per candle, oldest first. See DATA.md for how to obtain data.

The synthetic mode exists only so the example runs end-to-end with zero
setup; it is NOT market data and its result says nothing about real
performance. The result previously reported for this configuration on
real data was -0.45% (negative). Never trade real money on this.
"""
from __future__ import annotations

import csv
import json
import math
import random
import sys
from pathlib import Path

from strategy import run

HERE = Path(__file__).parent


def load_csv(path):
    with open(path, newline="") as fh:
        return [{k: float(row[k]) for k in ("open", "high", "low", "close")}
                for row in csv.DictReader(fh)]


def synthetic_candles(n=500, seed=42):
    rng, price, out = random.Random(seed), 100.0, []
    for i in range(n):
        drift = 0.15 * math.sin(i / 40.0)  # alternating compression/release regimes
        open_ = price
        close = price + drift + rng.gauss(0, 0.6)
        high = max(open_, close) + abs(rng.gauss(0, 0.3))
        low = min(open_, close) - abs(rng.gauss(0, 0.3))
        out.append({"open": open_, "high": high, "low": low, "close": close})
        price = close
    return out


def main():
    cfg = json.loads((HERE / "config.json").read_text())
    if len(sys.argv) > 1:
        candles, source = load_csv(sys.argv[1]), f"csv:{sys.argv[1]}"
    else:
        candles, source = synthetic_candles(), "synthetic seed=42 (NOT market data)"
    trades = run(candles, cfg)
    equity = 1.0
    for t in trades:
        equity *= 1.0 + t["net_return"]
    wins = sum(1 for t in trades if t["net_return"] > 0)
    result = {
        "source": source,
        "candles": len(candles),
        "config": cfg,
        "trades": len(trades),
        "win_rate": round(wins / len(trades), 4) if trades else None,
        "total_net_return_pct": round((equity - 1.0) * 100, 4),
        "trade_list": trades,
    }
    print(json.dumps(result, indent=2))
    return result


if __name__ == "__main__":
    main()
