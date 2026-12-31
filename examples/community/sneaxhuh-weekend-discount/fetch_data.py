#!/usr/bin/env python3
"""Builds the hourly BTCUSDT bar file this strategy was tested on.

Downloads Binance's public monthly kline archives, checks each one against the
SHA-256 Binance publishes beside it, and writes a single CSV for
`bytex catalog import-csv`. Standard library only; no account or key needed.

usage: python3 fetch_data.py OUTPUT.csv [CACHE_DIR]
"""
import csv
import hashlib
import io
import pathlib
import sys
import urllib.request
import zipfile
from concurrent.futures import ThreadPoolExecutor

BASE = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/"
MONTHS = [f"{y}-{m:02}" for y in range(2021, 2027) for m in range(1, 13) if (y, m) <= (2026, 11)]
HOUR_MS = 3_600_000


def fetch(name, cache):
    path = cache / name
    if not path.exists():
        with urllib.request.urlopen(BASE + name, timeout=60) as reply:
            path.write_bytes(reply.read())
    return path.read_bytes()


def month(label, cache):
    name = f"BTCUSDT-1h-{label}.zip"
    blob = fetch(name, cache)
    expected = fetch(name + ".CHECKSUM", cache).split()[0].decode()
    if hashlib.sha256(blob).hexdigest() != expected:
        raise SystemExit(f"checksum mismatch: {name}")
    with zipfile.ZipFile(io.BytesIO(blob)) as archive:
        text = archive.read(name.replace(".zip", ".csv")).decode()
    rows = []
    for row in csv.reader(io.StringIO(text)):
        if not row[0].isdigit():
            continue
        opened = int(row[0])
        if opened > 10**14:  # the archive switched from milliseconds to microseconds in 2025
            opened //= 1000
        # Binance stamps a bar with its open; the engine expects its close.
        rows.append([opened + HOUR_MS, *row[1:6]])
    return rows


def main():
    output = pathlib.Path(sys.argv[1])
    cache = pathlib.Path(sys.argv[2] if len(sys.argv) > 2 else "binance-archive")
    cache.mkdir(parents=True, exist_ok=True)
    with ThreadPoolExecutor(8) as pool:
        rows = [r for part in pool.map(lambda m: month(m, cache), MONTHS) for r in part]
    if any(b[0] <= a[0] for a, b in zip(rows, rows[1:])):
        raise SystemExit("bars are out of order")
    gaps = sum(b[0] - a[0] != HOUR_MS for a, b in zip(rows, rows[1:]))
    with output.open("w", newline="") as handle:
        writer = csv.writer(handle, lineterminator="\n")
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        writer.writerows(rows)
    print(f"{len(rows)} bars, {gaps} gaps, sha256 {hashlib.sha256(output.read_bytes()).hexdigest()}")


if __name__ == "__main__":
    main()
