#!/usr/bin/env python3
"""
Fetch public 1-hour BTCUSDT spot candles from Binance Vision (2024-01 through 2026-11),
convert timestamps to BYTEX bar-close unix_ms, verify dataset integrity and SHA-256,
and write the BYTEX instrument definition JSON outside examples/.

Zero third-party dependencies (Python 3.9+ standard library only).
"""

from __future__ import annotations

import argparse
import csv
import hashlib
import io
import json
import os
import urllib.request
import zipfile

MONTHS = [
    f"{year:04d}-{month:02d}"
    for year in (2024, 2025, 2026)
    for month in range(1, 13)
    if not (year == 2026 and month == 12)
]

EXPECTED_ROWS = 25_560
EXPECTED_SHA256 = "11084ff0c1cb8db32628f95fc09a47aee185e74fd86ce6b6b7402f6bdf9b8e92"

INSTRUMENT = {
    "kind": "CurrencyPair",
    "id": "bx-market:v2/BINANCE/BTCUSDT",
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


def open_time_to_ms(raw: str) -> int:
    val = int(raw)
    # Binance Vision switched kline timestamps from 13-digit ms to 16-digit us in Jan 2025.
    return val // 1000 if val >= 10**15 else val


def fetch_all(out_dir: str) -> None:
    os.makedirs(out_dir, exist_ok=True)
    csv_path = os.path.join(out_dir, "btcusdt_1h_binance_spot.csv")
    inst_path = os.path.join(out_dir, "binance-btcusdt.json")

    with open(inst_path, "w", encoding="utf-8", newline="\n") as f:
        json.dump(INSTRUMENT, f, indent=2)
        f.write("\n")

    rows: list[tuple[int, str, str, str, str, str]] = []
    for ym in MONTHS:
        url = f"https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-{ym}.zip"
        req = urllib.request.Request(url, headers={"User-Agent": "bytex-community-repro/1.0"})
        with urllib.request.urlopen(req, timeout=30) as resp:
            payload = resp.read()
        with zipfile.ZipFile(io.BytesIO(payload)) as zf:
            csv_name = zf.namelist()[0]
            with zf.open(csv_name) as member:
                reader = csv.reader(io.TextIOWrapper(member, encoding="utf-8"))
                for rec in reader:
                    if not rec or not rec[0].isdigit():
                        continue
                    close_ms = open_time_to_ms(rec[0]) + 3_600_000
                    rows.append((close_ms, rec[1], rec[2], rec[3], rec[4], rec[5]))

    rows.sort(key=lambda r: r[0])
    with open(csv_path, "w", encoding="utf-8", newline="\n") as f:
        f.write("timestamp,open,high,low,close,volume\n")
        for r in rows:
            f.write(f"{r[0]},{r[1]},{r[2]},{r[3]},{r[4]},{r[5]}\n")

    with open(csv_path, "rb") as f:
        digest = hashlib.sha256(f.read()).hexdigest()
    print(f"Wrote {len(rows)} bars to {csv_path}")
    print(f"SHA-256: {digest}")
    if len(rows) != EXPECTED_ROWS or digest != EXPECTED_SHA256:
        raise SystemExit(
            f"Checksum mismatch! Expected {EXPECTED_ROWS} rows / {EXPECTED_SHA256}, "
            f"got {len(rows)} rows / {digest}"
        )
    print(f"Wrote instrument JSON to {inst_path}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--out-dir", default="./data", help="Output directory (keep outside examples/)")
    args = parser.parse_args()
    fetch_all(args.out_dir)
