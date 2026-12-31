#!/usr/bin/env python3
"""
Download public Binance Spot BTCUSDT 4h klines (no API key required) into a deterministic CSV
for reproducible Bytex backtests.

Dataset window:
  2024-01-01T00:00:00Z .. 2026-01-01T00:00:00Z (exclusive end -> closed 4h bars covering 2024 and 2025).
  Binance kline timestamp is open time; Bytex time-aggregated bars use bar close timestamp (open_ms + 4h).
"""

from __future__ import annotations

import argparse
import csv
import hashlib
import json
import sys
import time
import urllib.request
from pathlib import Path

BASE_URL = "https://data-api.binance.vision/api/v3/klines"
INTERVAL_MS = 4 * 60 * 60 * 1000  # 4 hours in milliseconds
DEFAULT_START_MS = 1704067200000  # 2024-01-01T00:00:00Z
DEFAULT_END_MS = 1767225600000    # 2026-01-01T00:00:00Z


def fetch_klines(symbol: str, interval: str, start_ms: int, end_ms: int) -> list[list]:
    rows: list[list] = []
    cursor = start_ms
    while cursor < end_ms:
        url = (
            f"{BASE_URL}?symbol={symbol}&interval={interval}"
            f"&startTime={cursor}&endTime={end_ms - 1}&limit=1000"
        )
        req = urllib.request.Request(url, headers={"User-Agent": "bytex-community-strategy"})
        with urllib.request.urlopen(req, timeout=30) as resp:
            batch = json.loads(resp.read().decode("utf-8"))
        if not batch:
            break
        for k in batch:
            open_ms = int(k[0])
            if open_ms >= end_ms:
                break
            rows.append(k)
        next_cursor = int(batch[-1][0]) + INTERVAL_MS
        if next_cursor <= cursor:
            break
        cursor = next_cursor
        time.sleep(0.05)
    return rows


def main() -> int:
    parser = argparse.ArgumentParser(description="Fetch public Binance Spot BTCUSDT 4h bars to CSV.")
    parser.add_argument("--out", type=Path, required=True, help="Output CSV file path.")
    parser.add_argument("--start-ms", type=int, default=DEFAULT_START_MS)
    parser.add_argument("--end-ms", type=int, default=DEFAULT_END_MS)
    args = parser.parse_args()

    rows = fetch_klines("BTCUSDT", "4h", args.start_ms, args.end_ms)
    args.out.parent.mkdir(parents=True, exist_ok=True)
    with args.out.open("w", encoding="utf-8", newline="\n") as f:
        writer = csv.writer(f, lineterminator="\n")
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for k in rows:
            # Bar close timestamp (ms): openTime + 4h
            close_ts_ms = int(k[0]) + INTERVAL_MS
            writer.writerow([close_ts_ms, k[1], k[2], k[3], k[4], k[5]])

    digest = hashlib.sha256(args.out.read_bytes()).hexdigest()
    print(f"Wrote {len(rows)} bars to {args.out}")
    print(f"SHA-256: {digest}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
