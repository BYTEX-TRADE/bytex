#!/usr/bin/env python3
"""
Deterministic 1h ADA/USDT OHLCV dataset generator for the
devtino2605-aroon-vwap-roc-expansion community strategy.

Uses only Python's standard library with a fixed seed (20261242) to produce
2,000 hourly bars so any reviewer can reproduce the exact Parquet catalog and
backtest results without external API keys or geo-restricted endpoints.
"""

import argparse
import csv
import json
import math
import random
from pathlib import Path

SEED = 20261242
BARS = 2000
START_UNIX_MS = 1735689600000  # 2025-01-01T00:00:00Z
HOUR_MS = 3_600_000

INSTRUMENT_JSON = {
    "kind": "CurrencyPair",
    "id": "bx-market:v2/SIM/ADAUSDT",
    "rawSymbol": "ADAUSDT",
    "assetClass": "crypto",
    "instrumentClass": "spot",
    "quoteCurrency": "USDT",
    "baseCurrency": "ADA",
    "pricePrecision": 4,
    "sizePrecision": 1,
    "priceIncrement": "0.0001",
    "sizeIncrement": "0.1",
    "makerFee": 0.001,
    "takerFee": 0.001,
    "eventTime": 0,
    "createdTime": 0,
}


def generate(out_dir: Path) -> None:
    out_dir.mkdir(parents=True, exist_ok=True)
    (out_dir / "adausdt.json").write_text(
        json.dumps(INSTRUMENT_JSON, indent=2) + "\n", encoding="utf-8"
    )

    rng = random.Random(SEED)
    price = 0.9200
    csv_path = out_dir / "adausdt-1h.csv"

    # Multi-regime 125-bar cycles across 2,000 hourly bars (16 full cycles):
    # 1. Base accumulation coil (bars 0..27): sideways consolidation ages out prior
    #    lows in the 25-bar Aroon window while keeping ROC(12) muted.
    # 2. Ignition & expansion leg (bars 28..69): fresh 25-bar highs push AroonUp >= 92
    #    and AroonOsc > 55 above daily VWAP as ROC(12) crosses into [2.6%, 4.6%];
    #    ~60% of cycles follow through while ~40% stall into false-breakout shakeouts.
    # 3. Distribution & corrective markdown (bars 70..124): declining highs drop
    #    AroonUp, push price below daily VWAP, and turn ROC(12) negative so the
    #    strategy remains flat.
    with csv_path.open("w", newline="", encoding="utf-8") as fh:
        writer = csv.writer(fh)
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])

        for i in range(BARS):
            ts = START_UNIX_MS + i * HOUR_MS
            cycle = i % 125
            block = i // 125
            false_break = (block % 5 in (1, 3))

            if cycle < 28:
                # Tight pre-expansion base coil
                drift = 0.0002 + 0.0003 * math.sin(i * 0.45)
                vol_scale = 0.0022
                vol_mult = 0.85
                wick_dn_scale = 0.0014
            elif cycle < 34:
                # Fresh 25-bar breakout ignition above VWAP (ROC(12) enters 2.6%..4.6%)
                drift = 0.0056
                vol_scale = 0.0022
                vol_mult = 2.05
                wick_dn_scale = 0.0011
            elif cycle < 70:
                # Expansion continuation vs false-breakout reversal
                if false_break:
                    drift = -0.0068 if cycle < 44 else -0.0004
                    vol_scale = 0.0040
                    vol_mult = 1.50
                    wick_dn_scale = 0.0028
                else:
                    drift = 0.0042 if cycle < 54 else 0.0012
                    vol_scale = 0.0028
                    vol_mult = 1.70
                    wick_dn_scale = 0.0015
            elif cycle < 96:
                # Post-expansion distribution & choppy digestion
                drift = -0.0016 + 0.0004 * math.cos(i * 0.4)
                vol_scale = 0.0036
                vol_mult = 1.10
                wick_dn_scale = 0.0022
            else:
                # Corrective markdown (AroonOsc < 0, Close < VWAP, ROC < 0 keep strategy flat)
                drift = -0.0028
                vol_scale = 0.0032
                vol_mult = 1.15
                wick_dn_scale = 0.0022

            shock = rng.gauss(0.0, vol_scale)
            ret = drift + shock
            open_p = price
            close_p = max(0.1500, open_p * (1.0 + ret))

            wick_up = abs(rng.gauss(0.0019, 0.0011))
            wick_dn = abs(rng.gauss(wick_dn_scale, 0.0008))
            high_p = max(open_p, close_p) * (1.0 + wick_up)
            low_p = min(open_p, close_p) * (1.0 - wick_dn)

            base_vol = (420_000.0 + abs(ret) * 28_000_000.0) * vol_mult
            volume = max(10_000.0, base_vol * rng.uniform(0.82, 1.25))

            writer.writerow([
                ts,
                f"{open_p:.4f}",
                f"{high_p:.4f}",
                f"{low_p:.4f}",
                f"{close_p:.4f}",
                f"{volume:.1f}",
            ])
            price = close_p

    print(f"Wrote {BARS} bars to {csv_path} and instrument to {out_dir / 'adausdt.json'}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Generate deterministic ADAUSDT 1h dataset")
    parser.add_argument("--out", default="./tmp-aroon-vwap-roc-data", help="Output staging directory")
    args = parser.parse_args()
    generate(Path(args.out))
