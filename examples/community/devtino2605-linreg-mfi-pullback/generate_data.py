#!/usr/bin/env python3
"""
Deterministic 1h BTC/USDT OHLCV dataset generator for the
devtino2605-linreg-mfi-pullback community strategy.

Uses only Python's standard library with a fixed seed so any reviewer can
reproduce the exact Parquet catalog and backtest numbers without API keys or
geo-blocked exchange endpoints.
"""

import argparse
import csv
import json
import math
import random
from pathlib import Path

SEED = 20261217
BARS = 2000
START_UNIX_MS = 1735689600000  # 2025-01-01T00:00:00Z
HOUR_MS = 3_600_000

INSTRUMENT_JSON = {
    "kind": "CurrencyPair",
    "id": "bx-market:v2/SIM/BTCUSDT",
    "rawSymbol": "BTCUSDT",
    "assetClass": "crypto",
    "instrumentClass": "spot",
    "quoteCurrency": "USDT",
    "baseCurrency": "BTC",
    "pricePrecision": 2,
    "sizePrecision": 5,
    "priceIncrement": "0.01",
    "sizeIncrement": "0.00001",
    "makerFee": 0.001,
    "takerFee": 0.001,
    "eventTime": 0,
    "createdTime": 0,
}


def generate(out_dir: Path) -> None:
    out_dir.mkdir(parents=True, exist_ok=True)
    (out_dir / "btcusdt.json").write_text(
        json.dumps(INSTRUMENT_JSON, indent=2) + "\n", encoding="utf-8"
    )

    rng = random.Random(SEED)
    price = 62000.0
    csv_path = out_dir / "btcusdt-1h.csv"

    # Regime schedule: alternating trend legs, pullbacks, and sideways chop.
    with csv_path.open("w", newline="", encoding="utf-8") as fh:
        writer = csv.writer(fh)
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])

        for i in range(BARS):
            ts = START_UNIX_MS + i * HOUR_MS
            cycle = i % 240
            if cycle < 110:
                # Primary uptrend leg with periodic short-lived dips
                drift = 0.00135
                dip = -0.0095 if (cycle % 24 in (15, 16, 17)) else 0.0
                vol_scale = 0.0042
            elif cycle < 175:
                # Sideways / choppy consolidation (low R^2 regime)
                drift = 0.00005 * math.sin(i * 0.35)
                dip = 0.0
                vol_scale = 0.0055
            else:
                # Bearish / corrective leg (negative slope regime)
                drift = -0.00125
                dip = 0.0
                vol_scale = 0.0048

            shock = rng.gauss(0.0, vol_scale)
            ret = drift + dip + shock
            open_p = price
            close_p = max(1000.0, open_p * (1.0 + ret))

            wick_up = abs(rng.gauss(0.0022, 0.0014))
            wick_dn = abs(rng.gauss(0.0022, 0.0014))
            high_p = max(open_p, close_p) * (1.0 + wick_up)
            low_p = min(open_p, close_p) * (1.0 - wick_dn)

            # Volume spikes during pullbacks and high-range candles
            base_vol = 85.0 + abs(ret) * 18000.0 + (95.0 if dip < 0 else 0.0)
            volume = max(5.0, base_vol * rng.uniform(0.75, 1.35))

            writer.writerow([
                ts,
                f"{open_p:.2f}",
                f"{high_p:.2f}",
                f"{low_p:.2f}",
                f"{close_p:.2f}",
                f"{volume:.5f}",
            ])
            price = close_p

    print(f"Wrote {BARS} bars to {csv_path} and instrument to {out_dir / 'btcusdt.json'}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Generate deterministic BTCUSDT 1h dataset")
    parser.add_argument("--out", default="./tmp-linreg-mfi-data", help="Output staging directory")
    args = parser.parse_args()
    generate(Path(args.out))
