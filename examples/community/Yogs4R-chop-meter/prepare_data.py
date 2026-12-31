#!/usr/bin/env python3
"""Download Binance monthly BTCUSDT 1h klines, verify them and write one Engine CSV.

    python3 prepare_data.py 2019-12 2023-12 --dir work --out work/dev.csv

Every zip is checked against Binance's own .CHECKSUM file and against checksums.txt
next to this script. Months that checksums.txt does not list yet are appended to it.
Standard library only.
"""
import argparse
import csv
import hashlib
import io
import sys
import urllib.request
import zipfile
from datetime import datetime, timezone
from pathlib import Path

BASE = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/"
HOUR = 3_600_000
CHECKSUMS = Path(__file__).with_name("checksums.txt")


def months(first, last):
    year, month = map(int, first.split("-"))
    while f"{year}-{month:02}" <= last:
        yield f"{year}-{month:02}"
        year, month = (year + 1, 1) if month == 12 else (year, month + 1)


def fetch(url):
    with urllib.request.urlopen(url, timeout=60) as response:
        return response.read()


def verified_zip(month, folder, known):
    name = f"BTCUSDT-1h-{month}.zip"
    published = fetch(BASE + name + ".CHECKSUM").decode().split()[0]
    path = folder / name
    if not path.exists():
        path.write_bytes(fetch(BASE + name))
    actual = hashlib.sha256(path.read_bytes()).hexdigest()
    if actual != published or known.setdefault(name, actual) != actual:
        sys.exit(f"checksum mismatch: {name}")
    return path


def candles(path):
    with zipfile.ZipFile(path) as archive:
        text = archive.read(archive.namelist()[0]).decode()
    for row in csv.reader(io.StringIO(text)):
        if not row or not row[0].isdigit():
            continue  # some monthly files start with a header
        opened = int(row[0])
        if len(row[0]) >= 16:  # microseconds, used by spot files since 2025-01
            opened //= 1000
        if opened % HOUR:
            sys.exit(f"open time is not on the hour: {path.name} {row[0]}")
        yield opened, row[1:6]


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("first", help="YYYY-MM")
    parser.add_argument("last", help="YYYY-MM")
    parser.add_argument("--dir", type=Path, required=True, help="where the zips are kept")
    parser.add_argument("--out", type=Path, required=True, help="CSV to write")
    args = parser.parse_args()
    args.dir.mkdir(parents=True, exist_ok=True)

    known = {}
    if CHECKSUMS.exists():
        known = {name: digest for digest, name in map(str.split, CHECKSUMS.read_text().splitlines())}

    rows = []
    for month in months(args.first, args.last):
        rows += candles(verified_zip(month, args.dir, known))
    CHECKSUMS.write_text("".join(f"{known[name]}  {name}\n" for name in sorted(known)))

    missing = 0
    for (before, _), (after, _) in zip(rows, rows[1:]):
        if after <= before:
            sys.exit(f"candles out of order at {after}")
        if after - before > HOUR:
            count = (after - before) // HOUR - 1
            missing += count
            at = datetime.fromtimestamp((before + HOUR) / 1000, timezone.utc)
            print(f"missing {count} candle(s) opening from {at:%Y-%m-%d %H:%M} UTC")

    with args.out.open("w", newline="") as handle:
        writer = csv.writer(handle, lineterminator="\n")
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        # The Engine stamps a candle at its close.
        writer.writerows([opened + HOUR, *prices] for opened, prices in rows)
    print(f"{len(rows)} candles, {missing} missing hours, {args.out}")


if __name__ == "__main__":
    main()
