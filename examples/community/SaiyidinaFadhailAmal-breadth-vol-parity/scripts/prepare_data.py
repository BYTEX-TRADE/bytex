#!/usr/bin/env python3
"""
Fetch public 4-hour spot candles for 6 major Binance Spot pairs (BTCUSDT, ETHUSDT, SOLUSDT,
BNBUSDT, XRPUSDT, LINKUSDT) from Binance Vision (2024-01 through 2026-11), convert timestamps
to BYTEX bar-close unix_ms, verify exact row counts (6,390 x 6 = 38,340) and SHA-256 checksums,
and write the 6 BYTEX instrument definitions outside examples/.

Zero third-party dependencies (Python 3.9+ standard library only).
"""

from __future__ import annotations

import argparse
import concurrent.futures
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

EXPECTED_ROWS_PER_SYMBOL = 6_390

INSTRUMENTS = [
    ("BTCUSDT",  "BTC",  2, 5, "0.01",   "0.00001", "c01cac5f00ea4cbea3ed938f87df623de5552950c7877e397e3b920228dec35b"),
    ("ETHUSDT",  "ETH",  2, 4, "0.01",   "0.0001",  "0f5f9d1f04eb52862c059bcf6cba6dd4b5622ae3e8f5b995aefcc1a526502b16"),
    ("SOLUSDT",  "SOL",  2, 3, "0.01",   "0.001",   "50c8688a66fc5311f878f648c310991f163a9f11ea7ba988b3d33c6344d62103"),
    ("BNBUSDT",  "BNB",  2, 3, "0.01",   "0.001",   "81f8d7a8bef5a02e8938285343818a7f9c0d4257f1fcafcb6c43e8db530c94e6"),
    ("XRPUSDT",  "XRP",  4, 1, "0.0001", "0.1",     "0f9d1bd2b7b7e17d61c62faef740b638d614e2e307d08469d33fe32a3e494441"),
    ("LINKUSDT", "LINK", 2, 2, "0.01",   "0.01",    "697c6e9d60f107a0b999eff2ea442acea71ba52aecc888cc5a5f97f43c24c128"),
]


def open_time_to_ms(raw: str) -> int:
    val = int(raw)
    # Binance Vision switched kline timestamps from 13-digit ms to 16-digit us in Jan 2025.
    return val // 1000 if val >= 10**15 else val


def fetch_month(task: tuple[str, str]) -> tuple[str, list[tuple[int, str, str, str, str, str]]]:
    sym, ym = task
    url = f"https://data.binance.vision/data/spot/monthly/klines/{sym}/4h/{sym}-4h-{ym}.zip"
    req = urllib.request.Request(url, headers={"User-Agent": "bytex-community-repro/1.0"})
    with urllib.request.urlopen(req, timeout=30) as resp:
        payload = resp.read()
    rows: list[tuple[int, str, str, str, str, str]] = []
    with zipfile.ZipFile(io.BytesIO(payload)) as zf:
        with zf.open(zf.namelist()[0]) as member:
            for rec in csv.reader(io.TextIOWrapper(member, encoding="utf-8")):
                if not rec or not rec[0].isdigit():
                    continue
                close_ms = open_time_to_ms(rec[0]) + 14_400_000  # 4h bar close
                rows.append((close_ms, rec[1], rec[2], rec[3], rec[4], rec[5]))
    return sym, rows


def fetch_all(out_dir: str) -> None:
    os.makedirs(out_dir, exist_ok=True)
    tasks = [(spec[0], ym) for spec in INSTRUMENTS for ym in MONTHS]
    by_sym: dict[str, list[tuple[int, str, str, str, str, str]]] = {spec[0]: [] for spec in INSTRUMENTS}

    with concurrent.futures.ThreadPoolExecutor(max_workers=8) as pool:
        for sym, rows in pool.map(fetch_month, tasks):
            by_sym[sym].extend(rows)

    for sym, base, pp, sp, pi, si, expected_sha in INSTRUMENTS:
        inst = {
            "kind": "CurrencyPair",
            "id": f"bx-market:v2/BINANCE/{sym}",
            "rawSymbol": sym,
            "assetClass": "crypto",
            "instrumentClass": "spot",
            "quoteCurrency": "USDT",
            "baseCurrency": base,
            "pricePrecision": pp,
            "sizePrecision": sp,
            "priceIncrement": pi,
            "sizeIncrement": si,
            "makerFee": 0.001,
            "takerFee": 0.001,
            "eventTime": 0,
            "createdTime": 0,
        }
        inst_path = os.path.join(out_dir, f"binance-{sym.lower()}.json")
        with open(inst_path, "w", encoding="utf-8", newline="\n") as f:
            json.dump(inst, f, indent=2)
            f.write("\n")

        rows = sorted(by_sym[sym], key=lambda r: r[0])
        dedup: list[tuple[int, str, str, str, str, str]] = []
        last_ts = -1
        for r in rows:
            if r[0] != last_ts:
                dedup.append(r)
                last_ts = r[0]

        csv_path = os.path.join(out_dir, f"{sym.lower()}_4h_binance_spot.csv")
        with open(csv_path, "w", encoding="utf-8", newline="\n") as f:
            f.write("timestamp,open,high,low,close,volume\n")
            for r in dedup:
                f.write(f"{r[0]},{r[1]},{r[2]},{r[3]},{r[4]},{r[5]}\n")

        with open(csv_path, "rb") as f:
            digest = hashlib.sha256(f.read()).hexdigest()

        print(f"{sym:8s}: {len(dedup)} bars  SHA-256={digest}")
        if len(dedup) != EXPECTED_ROWS_PER_SYMBOL or digest != expected_sha:
            raise SystemExit(
                f"Checksum mismatch for {sym}! Expected {EXPECTED_ROWS_PER_SYMBOL} / {expected_sha}, "
                f"got {len(dedup)} / {digest}"
            )

    print(f"Verified all 6 instruments & 38,340 real 4h bars in {out_dir}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--out-dir", default="./data-bvp", help="Output directory (keep outside examples/)")
    args = parser.parse_args()
    fetch_all(args.out_dir)
