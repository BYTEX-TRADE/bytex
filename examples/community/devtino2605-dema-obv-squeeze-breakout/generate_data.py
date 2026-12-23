#!/usr/bin/env python3
"""
Deterministic 1h SOL/USDT OHLCV dataset generator for the
devtino2605-dema-obv-squeeze-breakout community strategy.

Uses only Python's standard library with a fixed seed so any reviewer can
reproduce the exact Parquet catalog and backtest figures without API keys or
geo-blocked exchange endpoints.
"""

import argparse
import csv
import json
import math
import random
from pathlib import Path

SEED = 20261221
BARS = 2160
START_UNIX_MS = 1735689600000  # 2025-01-01T00:00:00Z
HOUR_MS = 3_600_000

INSTRUMENT_JSON = {
    "kind": "CurrencyPair",
    "id": "bx-market:v2/SIM/SOLUSDT",
    "rawSymbol": "SOLUSDT",
    "assetClass": "crypto",
    "instrumentClass": "spot",
    "quoteCurrency": "USDT",
    "baseCurrency": "SOL",
    "pricePrecision": 2,
    "sizePrecision": 4,
    "priceIncrement": "0.01",
    "sizeIncrement": "0.0001",
    "makerFee": 0.001,
    "takerFee": 0.001,
    "eventTime": 0,
    "createdTime": 0,
}


def generate(out_dir: Path) -> None:
    out_dir.mkdir(parents=True, exist_ok=True)
    (out_dir / "solusdt.json").write_text(
        json.dumps(INSTRUMENT_JSON, indent=2) + "\n", encoding="utf-8"
    )

    rng = random.Random(SEED)
    price = 185.0
    csv_path = out_dir / "solusdt-1h.csv"

    # Regime schedule: alternating tight volatility-compression coils followed by
    # directional expansion legs (with occasional failed breakouts), sideways
    # digestion, and bearish markdowns (where DEMA fast < DEMA slow keeps the
    # strategy flat).
    with csv_path.open("w", newline="", encoding="utf-8") as fh:
        writer = csv.writer(fh)
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])

        for i in range(BARS):
            ts = START_UNIX_MS + i * HOUR_MS
            cycle = i % 240
            regime_idx = i // 240
            false_break_cycle = (regime_idx % 3 == 2)

            if cycle < 45:
                # Tight pre-breakout coil (low realized std dev, Bollinger inside Keltner)
                drift = 0.00025 + 0.00020 * math.sin(i * 0.45)
                impulse = 0.0
                vol_scale = 0.0022
                vol_mult = 0.85
            elif cycle < 115:
                # Squeeze release: 2 of 3 cycles trend higher; every 3rd cycle stalls/reverses
                if false_break_cycle:
                    drift = 0.0012 if cycle < 56 else -0.0009
                    impulse = 0.0105 if cycle in (45, 46) else 0.0
                    vol_scale = 0.0068
                    vol_mult = 1.8 if impulse > 0 else 1.2
                else:
                    drift = 0.00145
                    impulse = 0.0105 if cycle in (45, 46, 82, 83) else 0.0
                    vol_scale = 0.0064
                    vol_mult = 2.1 if impulse > 0 else 1.35
            elif cycle < 170:
                # Elevated-volatility range digestion
                drift = -0.0001 + 0.00045 * math.cos(i * 0.31)
                impulse = 0.0
                vol_scale = 0.0068
                vol_mult = 1.0
            else:
                # Bearish corrective markdown (DEMA filter keeps strategy flat)
                drift = -0.00145
                impulse = 0.0
                vol_scale = 0.0060
                vol_mult = 1.1

            shock = rng.gauss(0.0, vol_scale)
            ret = drift + impulse + shock
            open_p = price
            close_p = max(25.0, open_p * (1.0 + ret))

            wick_up = abs(rng.gauss(0.0028, 0.0018))
            wick_dn = abs(rng.gauss(0.0028, 0.0018))
            high_p = max(open_p, close_p) * (1.0 + wick_up)
            low_p = min(open_p, close_p) * (1.0 - wick_dn)

            base_vol = (1400.0 + abs(ret) * 185000.0) * vol_mult
            volume = max(50.0, base_vol * rng.uniform(0.75, 1.35))

            writer.writerow([
                ts,
                f"{open_p:.2f}",
                f"{high_p:.2f}",
                f"{low_p:.2f}",
                f"{close_p:.2f}",
                f"{volume:.4f}",
            ])
            price = close_p

    print(f"Wrote {BARS} bars to {csv_path} and instrument to {out_dir / 'solusdt.json'}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Generate deterministic SOLUSDT 1h dataset")
    parser.add_argument("--out", default="./tmp-dema-obv-squeeze-data", help="Output staging directory")
    args = parser.parse_args()
    generate(Path(args.out))
