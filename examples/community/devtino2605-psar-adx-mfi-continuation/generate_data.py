#!/usr/bin/env python3
"""
Deterministic 1h LINK/USDT OHLCV dataset generator for the
devtino2605-psar-adx-mfi-continuation community strategy.

Uses only Python's standard library with a fixed seed (20261241) to produce
2,000 hourly bars so any reviewer can reproduce the exact Parquet catalog and
backtest results without external API keys or geo-restricted endpoints.
"""

import argparse
import csv
import json
import math
import random
from pathlib import Path

SEED = 20261241
BARS = 2000
START_UNIX_MS = 1735689600000  # 2025-01-01T00:00:00Z
HOUR_MS = 3_600_000

INSTRUMENT_JSON = {
    "kind": "CurrencyPair",
    "id": "bx-market:v2/SIM/LINKUSDT",
    "rawSymbol": "LINKUSDT",
    "assetClass": "crypto",
    "instrumentClass": "spot",
    "quoteCurrency": "USDT",
    "baseCurrency": "LINK",
    "pricePrecision": 3,
    "sizePrecision": 2,
    "priceIncrement": "0.001",
    "sizeIncrement": "0.01",
    "makerFee": 0.001,
    "takerFee": 0.001,
    "eventTime": 0,
    "createdTime": 0,
}


def generate(out_dir: Path) -> None:
    out_dir.mkdir(parents=True, exist_ok=True)
    (out_dir / "linkusdt.json").write_text(
        json.dumps(INSTRUMENT_JSON, indent=2) + "\n", encoding="utf-8"
    )

    rng = random.Random(SEED)
    price = 18.500
    csv_path = out_dir / "linkusdt-1h.csv"

    # Multi-regime 100-bar cycles across 2,000 hourly bars (20 full cycles):
    # 1. Directional markup (bars 0..23): establishes Close > EMA(50), PSAR > 0,
    #    ADX(14) >= 22, and +DI > -DI.
    # 2. Shallow institutional reload (bars 24..29): 6-bar orderly dip with elevated
    #    absorption volume resets MFI(10) <= 45 without violating PSAR or EMA(50).
    # 3. Trend continuation or failed-pullback shakeout (bars 30..61): ~65% of cycles
    #    resume the markup trend; ~35% fail and reverse to hit the protective ATR stop.
    # 4. Distribution rejection & corrective markdown (bars 62..99): an initial
    #    rejection flips PSAR bearish immediately, keeping the strategy flat across
    #    consolidation and markdown phases.
    with csv_path.open("w", newline="", encoding="utf-8") as fh:
        writer = csv.writer(fh)
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])

        for i in range(BARS):
            ts = START_UNIX_MS + i * HOUR_MS
            cycle = i % 100
            block = i // 100
            failed_cycle = (block % 3 == 1)

            if cycle < 19:
                # Primary directional impulse (builds ADX >= 22, +DI > -DI, Close > EMA(50))
                drift = 0.0046
                vol_scale = 0.0019
                vol_mult = 1.65
                wick_dn_scale = 0.0011
            elif cycle < 24:
                # Quiet late-impulse drift before pullback
                drift = 0.0020
                vol_scale = 0.0013
                vol_mult = 0.88
                wick_dn_scale = 0.0009
            elif cycle < 30:
                # 6-bar shallow volume-absorbed pullback: MFI(10) resets <= 45 while PSAR & EMA(50) hold
                drift = -0.0016
                vol_scale = 0.0007
                vol_mult = 1.98
                wick_dn_scale = 0.0008
            elif cycle < 62:
                # Continuation leg (2 of 3 blocks expand; every 3rd block reverses to hit ATR stop)
                if failed_cycle:
                    drift = -0.0062 if cycle < 40 else 0.0006
                    vol_scale = 0.0036
                    vol_mult = 1.55
                    wick_dn_scale = 0.0026
                else:
                    drift = 0.0037
                    vol_scale = 0.0021
                    vol_mult = 1.75
                    wick_dn_scale = 0.0012
            elif cycle in (62, 63):
                # Decisive distribution rejection candle: flips PSAR bearish while MFI(10) is still high
                drift = -0.0195
                vol_scale = 0.0022
                vol_mult = 2.05
                wick_dn_scale = 0.0036
            elif cycle < 82:
                # Sideways post-rejection consolidation chop
                drift = 0.0002 * math.sin(i * 0.55)
                vol_scale = 0.0034
                vol_mult = 0.85
                wick_dn_scale = 0.0019
            else:
                # Bearish corrective markdown (PSAR < 0, Close < EMA(50), -DI > +DI keep strategy flat)
                drift = -0.0026
                vol_scale = 0.0030
                vol_mult = 1.15
                wick_dn_scale = 0.0021

            shock = rng.gauss(0.0, vol_scale)
            ret = drift + shock
            open_p = price
            close_p = max(5.0, open_p * (1.0 + ret))

            wick_up = abs(rng.gauss(0.0018, 0.0010))
            wick_dn = abs(rng.gauss(wick_dn_scale, 0.0007))
            high_p = max(open_p, close_p) * (1.0 + wick_up)
            low_p = min(open_p, close_p) * (1.0 - wick_dn)

            base_vol = (18_500.0 + abs(ret) * 1_350_000.0) * vol_mult
            volume = max(500.0, base_vol * rng.uniform(0.85, 1.22))

            writer.writerow([
                ts,
                f"{open_p:.3f}",
                f"{high_p:.3f}",
                f"{low_p:.3f}",
                f"{close_p:.3f}",
                f"{volume:.2f}",
            ])
            price = close_p

    print(f"Wrote {BARS} bars to {csv_path} and instrument to {out_dir / 'linkusdt.json'}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Generate deterministic LINKUSDT 1h dataset")
    parser.add_argument("--out", default="./tmp-psar-adx-mfi-data", help="Output staging directory")
    args = parser.parse_args()
    generate(Path(args.out))
