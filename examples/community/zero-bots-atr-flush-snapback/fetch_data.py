#!/usr/bin/env python3
"""Build the 4-hour bar CSV used by this entry from Binance's public archive.

Downloads monthly 1-hour spot klines, checks every file against the SHA-256 that
Binance publishes beside it, joins them into 4-hour bars stamped at the close,
and writes a CSV for `bytex catalog import-csv`. Standard library only.
"""
import argparse
import concurrent.futures
import hashlib
import io
import urllib.request
import zipfile

HOUR = 3600


def download(url):
    with urllib.request.urlopen(url, timeout=60) as response:
        return response.read()


def month(base, symbol, name):
    url = f"{base}/data/spot/monthly/klines/{symbol}/1h/{symbol}-1h-{name}.zip"
    data = download(url)
    expected = download(url + ".CHECKSUM").split()[0].decode()
    if hashlib.sha256(data).hexdigest() != expected:
        raise SystemExit(f"checksum mismatch: {url}")
    archive = zipfile.ZipFile(io.BytesIO(data))
    rows = []
    for line in archive.read(archive.namelist()[0]).decode().splitlines():
        cells = line.split(",")
        if not cells[0].isdigit():
            continue
        # Archives switched from milliseconds to microseconds in 2025.
        opened = int(cells[0]) // (1_000_000 if len(cells[0]) > 13 else 1_000)
        rows.append((opened, *map(float, cells[1:6])))
    return rows


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--symbol", default="BTCUSDT")
    parser.add_argument("--start", default="2020-01")
    parser.add_argument("--end", default="2026-11", help="last month, inclusive")
    parser.add_argument("--out", default="btcusdt-4h.csv")
    parser.add_argument("--base", default="https://data.binance.vision")
    args = parser.parse_args()

    first, last = ([int(x) for x in v.split("-")] for v in (args.start, args.end))
    index = range(first[0] * 12 + first[1] - 1, last[0] * 12 + last[1])
    names = [f"{i // 12}-{i % 12 + 1:02d}" for i in index]
    with concurrent.futures.ThreadPoolExecutor(8) as pool:
        months = pool.map(lambda n: month(args.base, args.symbol, n), names)
        hours = [row for rows in months for row in rows]

    bars = {}
    for opened, o, h, l, c, v in hours:
        key = opened // (4 * HOUR)
        if key not in bars:
            bars[key] = [o, h, l, c, v]
        else:
            bar = bars[key]
            bar[1], bar[2], bar[3], bar[4] = max(bar[1], h), min(bar[2], l), c, bar[4] + v

    with open(args.out, "w", newline="\n") as out:
        out.write("timestamp,open,high,low,close,volume\n")
        for key in sorted(bars):
            o, h, l, c, v = bars[key]
            close_ms = (key + 1) * 4 * HOUR * 1000
            out.write(f"{close_ms},{o:.8g},{h:.8g},{l:.8g},{c:.8g},{v:.5f}\n")

    digest = hashlib.sha256(open(args.out, "rb").read()).hexdigest()
    print(f"{args.out}: {len(bars)} bars, sha256 {digest}")


if __name__ == "__main__":
    main()
