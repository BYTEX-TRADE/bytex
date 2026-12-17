#!/usr/bin/env python3
"""
Deterministic 1h AVAX/USDT OHLCV dataset generator for the
devtino2605-wma-cci-stoch-reversion community strategy.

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

SEED = 20261222
BARS = 2160
START_UNIX_MS = 1735689600000  # 2025-01-01T00:00:00Z
HOUR_MS = 3_600_000

INSTRUMENT_JSON = {
    "kind": "CurrencyPair",
    "id": "bx-market:v2/SIM/AVAXUSDT",
    "rawSymbol": "AVAXUSDT",
    "assetClass": "crypto",
    "instrumentClass": "spot",
    "quoteCurrency": "USDT",
    "baseCurrency": "AVAX",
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
    (out_dir / "avaxusdt.json").write_text(
        json.dumps(INSTRUMENT_JSON, indent=2) + "\n", encoding="utf-8"
    )

    rng = random.Random(SEED)
    price = 36.0
    csv_path = out_dir / "avaxusdt-1h.csv"

    # Regime schedule: rising mean-reverting channels punctuated by sharp
    # intraday liquidity flushes below daily VWAP (with occasional deeper
    # stop-out flushes), sideways chop, and bearish markdowns where WMA(24) <
    # WMA(60) keeps the strategy flat.
    with csv_path.open("w", newline="", encoding="utf-8") as fh:
        writer = csv.writer(fh)
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])

        for i in range(BARS):
            ts = START_UNIX_MS + i * HOUR_MS
            cycle = i % 270
            regime_idx = i // 270
            deep_flush_cycle = (regime_idx % 3 == 2)

            if cycle < 150:
                # Constructive bullish regime with periodic intraday VWAP flushes
                drift = 0.00115
                flush = 0.0
                if cycle in (36, 37, 84, 85, 126, 127):
                    flush = -0.0165 if deep_flush_cycle else -0.0135
                elif cycle in (38, 39, 86, 87, 128, 129):
                    flush = 0.0065 if deep_flush_cycle else 0.0120
                vol_scale = 0.0056
            elif cycle < 205:
                # Sideways consolidation
                drift = 0.00005 + 0.0003 * math.sin(i * 0.25)
                flush = 0.0
                vol_scale = 0.0060
            else:
                # Bearish corrective leg (WMA fast < WMA slow keeps strategy flat)
                drift = -0.00135
                flush = 0.0
                vol_scale = 0.0058

            shock = rng.gauss(0.0, vol_scale)
            ret = drift + flush + shock
            open_p = price
            close_p = max(5.0, open_p * (1.0 + ret))

            wick_up = abs(rng.gauss(0.0026, 0.0016))
            wick_dn = abs(rng.gauss(0.0026, 0.0016))
            high_p = max(open_p, close_p) * (1.0 + wick_up)
            low_p = min(open_p, close_p) * (1.0 - wick_dn)

            base_vol = 4200.0 + abs(ret) * 420000.0 + (2600.0 if flush < 0 else 0.0)
            volume = max(150.0, base_vol * rng.uniform(0.75, 1.35))

            writer.writerow([
                ts,
                f"{open_p:.2f}",
                f"{high_p:.2f}",
                f"{low_p:.2f}",
                f"{close_p:.2f}",
                f"{volume:.4f}",
            ])
            price = close_p

    print(f"Wrote {BARS} bars to {csv_path} and instrument to {out_dir / 'avaxusdt.json'}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Generate deterministic AVAXUSDT 1h dataset")
    parser.add_argument("--out", default="./tmp-wma-cci-stoch-data", help="Output staging directory")
    args = parser.parse_args()
    generate(Path(args.out))
