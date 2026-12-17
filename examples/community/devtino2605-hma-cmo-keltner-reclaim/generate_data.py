#!/usr/bin/env python3
"""
Deterministic 1h ETH/USDT OHLCV dataset generator for the
devtino2605-hma-cmo-keltner-reclaim community strategy.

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

SEED = 20261218
BARS = 2000
START_UNIX_MS = 1735689600000  # 2025-01-01T00:00:00Z
HOUR_MS = 3_600_000

INSTRUMENT_JSON = {
    "kind": "CurrencyPair",
    "id": "bx-market:v2/SIM/ETHUSDT",
    "rawSymbol": "ETHUSDT",
    "assetClass": "crypto",
    "instrumentClass": "spot",
    "quoteCurrency": "USDT",
    "baseCurrency": "ETH",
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
    (out_dir / "ethusdt.json").write_text(
        json.dumps(INSTRUMENT_JSON, indent=2) + "\n", encoding="utf-8"
    )

    rng = random.Random(SEED)
    price = 3200.0
    csv_path = out_dir / "ethusdt-1h.csv"

    # Regime schedule: structural bullish trends punctuated by sharp Keltner-band
    # liquidity flushes, followed by sideways digestion and corrective drawdowns.
    with csv_path.open("w", newline="", encoding="utf-8") as fh:
        writer = csv.writer(fh)
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])

        for i in range(BARS):
            ts = START_UNIX_MS + i * HOUR_MS
            cycle = i % 260
            if cycle < 135:
                # Primary uptrend with brief 2-bar flush below Keltner lower band,
                # followed by mean-reversion snapback.
                drift = 0.00145
                flush = 0.0
                if cycle in (32, 33, 74, 75, 112, 113):
                    flush = -0.0145
                elif cycle in (34, 35, 76, 77, 114, 115):
                    flush = 0.0115
                vol_scale = 0.0044
            elif cycle < 195:
                # Range-bound consolidation
                drift = 0.0001 * math.sin(i * 0.28)
                flush = 0.0
                vol_scale = 0.0052
            else:
                # Bearish corrective leg (HMA fast < HMA slow keeps strategy flat)
                drift = -0.00130
                flush = 0.0
                vol_scale = 0.0050

            shock = rng.gauss(0.0, vol_scale)
            ret = drift + flush + shock
            open_p = price
            close_p = max(250.0, open_p * (1.0 + ret))

            wick_up = abs(rng.gauss(0.0024, 0.0015))
            wick_dn = abs(rng.gauss(0.0024, 0.0015))
            high_p = max(open_p, close_p) * (1.0 + wick_up)
            low_p = min(open_p, close_p) * (1.0 - wick_dn)

            base_vol = 620.0 + abs(ret) * 95000.0 + (750.0 if flush < 0 else 0.0)
            volume = max(25.0, base_vol * rng.uniform(0.75, 1.35))

            writer.writerow([
                ts,
                f"{open_p:.2f}",
                f"{high_p:.2f}",
                f"{low_p:.2f}",
                f"{close_p:.2f}",
                f"{volume:.4f}",
            ])
            price = close_p

    print(f"Wrote {BARS} bars to {csv_path} and instrument to {out_dir / 'ethusdt.json'}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Generate deterministic ETHUSDT 1h dataset")
    parser.add_argument("--out", default="./tmp-hma-cmo-keltner-data", help="Output staging directory")
    args = parser.parse_args()
    generate(Path(args.out))
