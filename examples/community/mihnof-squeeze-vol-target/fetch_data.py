#!/usr/bin/env python3
"""
Deterministic downloader for public Binance BTCUSDT 1h spot klines.
Writes UTC close-stamped OHLCV CSV compatible with `bytex catalog import-csv`
and prints the SHA-256 checksum for exact reproducibility.
"""
import csv
import hashlib
import json
import sys
import urllib.parse
import urllib.request
from pathlib import Path

SYMBOL = "BTCUSDT"
INTERVAL = "1h"
# 2025-01-01T00:00:00Z to 2026-12-01T00:00:00Z (openTime in ms)
START_MS = 1735689600000
END_MS = 1796083200000
BASE_URL = "https://data-api.binance.vision/api/v3/klines"


def fetch_klines(symbol: str, interval: str, start_ms: int, end_ms: int) -> list[list]:
    rows: list[list] = []
    cursor = start_ms
    while cursor < end_ms:
        params = urllib.parse.urlencode({
            "symbol": symbol,
            "interval": interval,
            "startTime": cursor,
            "endTime": end_ms - 1,
            "limit": 1000,
        })
        req = urllib.request.Request(
            f"{BASE_URL}?{params}",
            headers={"User-Agent": "bytex-community-strategy/1.0"},
        )
        with urllib.request.urlopen(req, timeout=30) as resp:
            batch = json.loads(resp.read().decode("utf-8"))
        if not batch:
            break
        rows.extend(batch)
        last_open = int(batch[-1][0])
        if last_open < cursor:
            break
        cursor = last_open + 3600_000
    return rows


def main() -> None:
    out_path = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("btcusdt-1h-2025-2026.csv")
    out_path.parent.mkdir(parents=True, exist_ok=True)
    klines = fetch_klines(SYMBOL, INTERVAL, START_MS, END_MS)
    if not klines:
        raise SystemExit("No klines returned from Binance public API.")

    # Use bar close timestamp (openTime + 3600_000 ms) so each bar is stamped at close.
    with out_path.open("w", newline="", encoding="utf-8") as f:
        writer = csv.writer(f)
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for k in klines:
            close_ts_ms = int(k[0]) + 3600_000
            writer.writerow([close_ts_ms, k[1], k[2], k[3], k[4], k[5]])

    digest = hashlib.sha256(out_path.read_bytes()).hexdigest()
    print(f"Wrote {len(klines)} bars to {out_path}")
    print(f"First open_ms={klines[0][0]} Last open_ms={klines[-1][0]}")
    print(f"SHA256={digest}")


if __name__ == "__main__":
    main()
