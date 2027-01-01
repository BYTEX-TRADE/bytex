#!/usr/bin/env python3
"""Fetch public Binance spot ETHUSDT 4h klines and verify against the committed SHA-256 checksum.

Never overwrites data/ethusdt-4h.csv.sha256. Downloads to a temporary file first,
checks the SHA-256 against the committed checksum file, and exits non-zero on mismatch.

No API key required. Uses Binance's official public market-data mirror (data-api.binance.vision).
Period: 2025-01-01 00:00:00 UTC through 2026-12-30 23:59:59 UTC (closed candles only).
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

SYMBOL = "ETHUSDT"
INTERVAL = "4h"
START = int(dt.datetime(2025, 1, 1, 0, 0, tzinfo=dt.timezone.utc).timestamp() * 1000)
END = int(dt.datetime(2026, 12, 30, 23, 59, 59, tzinfo=dt.timezone.utc).timestamp() * 1000)
STEP_MS = 4 * 60 * 60 * 1000
BASE_URL = "https://data-api.binance.vision/api/v3/klines"


def fetch_chunk(start_ms: int, end_ms: int) -> list:
    params = urllib.parse.urlencode(
        {"symbol": SYMBOL, "interval": INTERVAL, "startTime": start_ms, "endTime": end_ms, "limit": 1000}
    )
    req = urllib.request.Request(f"{BASE_URL}?{params}", headers={"User-Agent": "bytex-hackathon-fetch/1.0"})
    with urllib.request.urlopen(req, timeout=20) as resp:
        return json.loads(resp.read().decode("utf-8"))


def read_expected_sha256(checksum_path: Path) -> str:
    if not checksum_path.is_file():
        raise FileNotFoundError(
            f"Missing committed checksum file: {checksum_path}. "
            "This script will not overwrite or generate a checksum; restore the committed file first."
        )
    first_line = checksum_path.read_text(encoding="utf-8").strip().splitlines()[0]
    expected = first_line.split()[0].strip().lower()
    if len(expected) != 64:
        raise ValueError(f"Invalid SHA-256 checksum in {checksum_path}: {first_line!r}")
    return expected


def main() -> None:
    out_dir = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).resolve().parent / "data"
    out_dir.mkdir(parents=True, exist_ok=True)
    csv_path = out_dir / "ethusdt-4h.csv"
    checksum_path = out_dir / "ethusdt-4h.csv.sha256"

    expected = read_expected_sha256(checksum_path)

    rows: list[list] = []
    cursor = START
    while cursor <= END:
        chunk = fetch_chunk(cursor, END)
        if not chunk:
            break
        for k in chunk:
            open_time = int(k[0])
            if open_time > END:
                break
            rows.append([open_time, k[1], k[2], k[3], k[4], k[5]])
        last_open = int(chunk[-1][0])
        if last_open < cursor:
            break
        cursor = last_open + STEP_MS
        if len(chunk) < 1000:
            break

    if not rows:
        print("ERROR: No bars downloaded from Binance mirror.", file=sys.stderr)
        sys.exit(1)

    seen: dict[int, list] = {}
    for r in rows:
        seen[r[0]] = r
    ordered = [seen[t] for t in sorted(seen)]

    fd, tmp_name = tempfile.mkstemp(prefix="ethusdt-4h-", suffix=".csv", dir=out_dir)
    os.close(fd)
    tmp_path = Path(tmp_name)
    try:
        with tmp_path.open("w", newline="", encoding="utf-8") as f:
            w = csv.writer(f)
            w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
            w.writerows(ordered)

        actual = hashlib.sha256(tmp_path.read_bytes()).hexdigest().lower()
        if actual != expected:
            tmp_path.unlink(missing_ok=True)
            print(
                f"ERROR: SHA-256 mismatch for downloaded ethusdt-4h.csv!\n"
                f"  expected (from {checksum_path}): {expected}\n"
                f"  actual   (downloaded):           {actual}\n"
                "Refusing to overwrite the CSV or checksum file.",
                file=sys.stderr,
            )
            sys.exit(1)

        tmp_path.replace(csv_path)
    except Exception:
        tmp_path.unlink(missing_ok=True)
        raise

    first_ts = dt.datetime.fromtimestamp(ordered[0][0] / 1000, tz=dt.timezone.utc).isoformat()
    last_ts = dt.datetime.fromtimestamp(ordered[-1][0] / 1000, tz=dt.timezone.utc).isoformat()
    print(f"Verified SHA-256 OK ({actual})")
    print(f"Wrote {len(ordered)} bars ({first_ts} .. {last_ts}) -> {csv_path}")


if __name__ == "__main__":
    main()
