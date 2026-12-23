"""Download the hourly Binance spot archive, verify it, and write the CSV `bytex catalog import-csv` reads.

    python fetch_data.py BTCUSDT 2021-01 2026-11 btcusdt-1h.csv

Python 3.9+, standard library only. Each month is checked against the SHA-256 Binance publishes beside it, and the
SHA-256 of the finished CSV is printed so that two machines can compare one line. Candles are stamped with their close.
"""
import csv
import hashlib
import io
import sys
import urllib.request
import zipfile
from concurrent.futures import ThreadPoolExecutor

ROOT = "https://data.binance.vision/data/spot/monthly/klines"
HOUR_MS = 3_600_000


def months(first, last):
    year, month = map(int, first.split("-"))
    while f"{year}-{month:02d}" <= last:
        yield f"{year}-{month:02d}"
        year, month = (year + 1, 1) if month == 12 else (year, month + 1)


def get(url):
    with urllib.request.urlopen(url, timeout=60) as response:
        return response.read()


def month_rows(symbol, month):
    name = f"{symbol}-1h-{month}"
    archive = get(f"{ROOT}/{symbol}/1h/{name}.zip")
    published = get(f"{ROOT}/{symbol}/1h/{name}.zip.CHECKSUM").split()[0].decode()
    if hashlib.sha256(archive).hexdigest() != published:
        raise SystemExit(f"{name}: checksum mismatch")
    rows = []
    with zipfile.ZipFile(io.BytesIO(archive)) as z:
        for row in csv.reader(io.StringIO(z.read(f"{name}.csv").decode())):
            if not row[0].isdigit():
                continue
            opened = int(row[0])
            if opened >= 10**15:  # the archive switched to microseconds in 2025
                opened //= 1000
            rows.append((opened + HOUR_MS, *row[1:6]))
    return rows


def main():
    symbol, first, last, target = sys.argv[1:]
    with ThreadPoolExecutor(6) as pool:
        rows = [row for part in pool.map(lambda m: month_rows(symbol, m), months(first, last)) for row in part]
    if any(b[0] <= a[0] for a, b in zip(rows, rows[1:])):
        raise SystemExit("candles are out of order")
    text = "timestamp,open,high,low,close,volume\n" + "".join(",".join(map(str, row)) + "\n" for row in rows)
    with open(target, "w", encoding="ascii", newline="") as f:
        f.write(text)
    missing = (rows[-1][0] - rows[0][0]) // HOUR_MS + 1 - len(rows)
    print(f"{target}: {len(rows)} candles, {missing} hours missing from the archive")
    print("sha256", hashlib.sha256(text.encode()).hexdigest())


main()
