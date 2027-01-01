#!/usr/bin/env python3
"""Fetch public Binance spot klines for the OBV divergence pullback submission and verify SHA-256.

Usage: python3 fetch_data.py <dataset> <output-dir>
  dataset: btcusdt-1h (primary, 2025-01-01 .. 2026-12-31 UTC)
           ethusdt-1h (out-of-sample pair, 2025-01-01 .. 2026-12-31 UTC)
           btcusdt-4h-2023-2024 (out-of-sample period, 2023-01-01 .. 2024-12-31 UTC)

No API key required. Uses Binance's official public market-data mirror (data-api.binance.vision).
Writes <output-dir>/<dataset>.csv only if its SHA-256 matches the committed data/<dataset>.csv.sha256.
"""
from __future__ import annotations

import csv
import datetime as dt
import hashlib
import json
import os
import sys
import tempfile
import urllib.parse
import urllib.request
from pathlib import Path

HOUR = 60 * 60 * 1000
DATASETS = {
    "btcusdt-1h": ("BTCUSDT", "1h", "2025-01-01T00:00:00", "2026-12-31T23:59:59", HOUR),
    "ethusdt-1h": ("ETHUSDT", "1h", "2025-01-01T00:00:00", "2026-12-31T23:59:59", HOUR),
    "btcusdt-4h-2023-2024": ("BTCUSDT", "4h", "2023-01-01T00:00:00", "2024-12-31T23:59:59", 4 * HOUR),
}
BASE_URL = "https://data-api.binance.vision/api/v3/klines"


def ms(iso: str) -> int:
    return int(dt.datetime.fromisoformat(iso).replace(tzinfo=dt.timezone.utc).timestamp() * 1000)


def fetch_chunk(symbol: str, interval: str, start_ms: int, end_ms: int) -> list:
    params = urllib.parse.urlencode(
        {"symbol": symbol, "interval": interval, "startTime": start_ms, "endTime": end_ms, "limit": 1000}
    )
    req = urllib.request.Request(f"{BASE_URL}?{params}", headers={"User-Agent": "bytex-hackathon-fetch/1.0"})
    with urllib.request.urlopen(req, timeout=30) as resp:
        return json.loads(resp.read().decode("utf-8"))


def main() -> None:
    if len(sys.argv) < 2 or sys.argv[1] not in DATASETS:
        print(f"Usage: python3 fetch_data.py <{'|'.join(DATASETS)}> [output-dir]", file=sys.stderr)
        sys.exit(2)
    name = sys.argv[1]
    symbol, interval, start, end, step = DATASETS[name]
    here = Path(__file__).resolve().parent
    out_dir = Path(sys.argv[2]) if len(sys.argv) > 2 else here / "data"
    out_dir.mkdir(parents=True, exist_ok=True)
    checksum_path = here / "data" / f"{name}.csv.sha256"
    expected = checksum_path.read_text(encoding="utf-8").strip().split()[0].lower()

    start_ms, end_ms = ms(start), ms(end)
    rows: dict[int, list] = {}
    cursor = start_ms
    while cursor <= end_ms:
        chunk = fetch_chunk(symbol, interval, cursor, end_ms)
        if not chunk:
            break
        for k in chunk:
            if int(k[0]) <= end_ms:
                rows[int(k[0])] = [int(k[0]), k[1], k[2], k[3], k[4], k[5]]
        last = int(chunk[-1][0])
        if last < cursor or len(chunk) < 1000:
            break
        cursor = last + step

    if not rows:
        print("ERROR: no bars downloaded.", file=sys.stderr)
        sys.exit(1)

    fd, tmp_name = tempfile.mkstemp(prefix=f"{name}-", suffix=".csv", dir=out_dir)
    os.close(fd)
    tmp_path = Path(tmp_name)
    with tmp_path.open("w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for t in sorted(rows):
            w.writerow(rows[t])
    actual = hashlib.sha256(tmp_path.read_bytes()).hexdigest().lower()
    if actual != expected:
        tmp_path.unlink(missing_ok=True)
        print(f"ERROR: SHA-256 mismatch for {name}.csv\n  expected {expected}\n  actual   {actual}", file=sys.stderr)
        sys.exit(1)
    csv_path = out_dir / f"{name}.csv"
    tmp_path.replace(csv_path)
    fmt = lambda t: dt.datetime.fromtimestamp(t / 1000, tz=dt.timezone.utc).isoformat()
    keys = sorted(rows)
    print(f"Verified SHA-256 OK ({actual})")
    print(f"Wrote {len(rows)} bars ({fmt(keys[0])} .. {fmt(keys[-1])}) -> {csv_path}")


if __name__ == "__main__":
    main()
