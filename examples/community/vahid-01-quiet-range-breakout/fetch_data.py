"""Download Binance spot 1h klines (BTCUSDT unless a symbol is given) and write one CSV the Bytex catalog can import.

Source: https://data.binance.vision (Binance public data, monthly kline archives).
Each archive is verified against the .CHECKSUM file published beside it.
Standard library only.  Usage:  python fetch_data.py <output.csv> [first YYYY-MM] [last YYYY-MM] [symbol]
"""
import csv
import hashlib
import io
import sys
import urllib.request
import zipfile

BASE = "https://data.binance.vision/data/spot/monthly/klines/{0}/1h/{0}-1h-{1}.zip"


def months(first, last):
    y, m = map(int, first.split("-"))
    ly, lm = map(int, last.split("-"))
    while (y, m) <= (ly, lm):
        yield f"{y:04d}-{m:02d}"
        y, m = (y + 1, 1) if m == 12 else (y, m + 1)


def get(url):
    with urllib.request.urlopen(url, timeout=60) as response:
        return response.read()


def main():
    out = sys.argv[1]
    first = sys.argv[2] if len(sys.argv) > 2 else "2023-01"
    last = sys.argv[3] if len(sys.argv) > 3 else "2026-11"
    symbol = sys.argv[4] if len(sys.argv) > 4 else "BTCUSDT"
    rows = []
    for month in months(first, last):
        url = BASE.format(symbol, month)
        blob = get(url)
        expected = get(url + ".CHECKSUM").decode().split()[0]
        actual = hashlib.sha256(blob).hexdigest()
        if actual != expected:
            raise SystemExit(f"{month}: checksum mismatch ({actual} != {expected})")
        with zipfile.ZipFile(io.BytesIO(blob)) as archive:
            text = archive.read(archive.namelist()[0]).decode()
        for line in csv.reader(io.StringIO(text)):
            if not line or not line[0].isdigit():
                continue  # header row in some archives
            opened = int(line[0])
            if opened > 10**14:  # archives from 2025 on are in microseconds
                opened //= 1000
            # Bytex stamps a bar at its close; a 1h bar opened at t closes at t + 1h.
            rows.append((opened + 3_600_000, line[1], line[2], line[3], line[4], line[5]))
    rows.sort()
    for previous, current in zip(rows, rows[1:]):
        if current[0] == previous[0]:
            raise SystemExit(f"duplicate bar at {current[0]}")
    with open(out, "w", newline="") as handle:
        writer = csv.writer(handle, lineterminator="\n")
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        writer.writerows(rows)
    digest = hashlib.sha256(open(out, "rb").read()).hexdigest()
    gaps = sum(1 for a, b in zip(rows, rows[1:]) if b[0] - a[0] != 3_600_000)
    print(f"{len(rows)} bars, {gaps} gaps, sha256 {digest}")


if __name__ == "__main__":
    main()
