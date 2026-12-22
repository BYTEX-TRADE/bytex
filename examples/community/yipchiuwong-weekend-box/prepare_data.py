#!/usr/bin/env python3
"""Build the input files this strategy is tested on from Binance's public archive.

Standard library only. Downloads the monthly BTCUSDT 1h spot archives, checks every
one against the SHA-256 file Binance publishes beside it, and writes

  <out>/btcusdt-1h.csv   hourly candles
  <out>/btcusdt-1d.csv   UTC daily candles, aggregated from the same hourly rows
  <out>/instrument.json  the BTCUSDT definition the catalog needs, fees included

A row is stamped with the candle's CLOSE boundary (open time + interval), because the
engine treats a bar's timestamp as the moment it is known.
"""
import argparse
import csv
import hashlib
import io
import json
import os
import urllib.request
import zipfile
from concurrent.futures import ThreadPoolExecutor
from decimal import Decimal

BASE = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/"
FIRST, LAST = (2022, 1), (2026, 11)
INSTRUMENT = {
    "kind": "CurrencyPair",
    "id": "bx-market:v2/BINANCE/BTCUSDT",
    "rawSymbol": "BTCUSDT",
    "assetClass": "crypto",
    "instrumentClass": "spot",
    "quoteCurrency": "USDT",
    "baseCurrency": "BTC",
    "pricePrecision": 2,
    "sizePrecision": 5,
    "priceIncrement": "0.01",
    "sizeIncrement": "0.00001",
    "makerFee": 0.001,
    "takerFee": 0.001,
    "eventTime": 0,
    "createdTime": 0,
}
HOUR = 3_600_000
DAY = 24 * HOUR


def months():
    y, m = FIRST
    while (y, m) <= LAST:
        yield f"BTCUSDT-1h-{y}-{m:02d}.zip"
        y, m = (y, m + 1) if m < 12 else (y + 1, 1)


def fetch(name, cache):
    for item in (name, name + ".CHECKSUM"):
        path = os.path.join(cache, item)
        if not os.path.exists(path):
            with urllib.request.urlopen(BASE + item, timeout=60) as response:
                body = response.read()
            with open(path + ".part", "wb") as handle:
                handle.write(body)
            os.replace(path + ".part", path)
    with open(os.path.join(cache, name), "rb") as handle:
        body = handle.read()
    with open(os.path.join(cache, name + ".CHECKSUM"), encoding="ascii") as handle:
        expected = handle.read().split()[0]
    if hashlib.sha256(body).hexdigest() != expected:
        raise SystemExit(f"checksum mismatch: {name}")
    return body


def write(path, rows):
    with open(path, "w", newline="", encoding="ascii") as handle:
        out = csv.writer(handle, lineterminator="\n")
        out.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        out.writerows(rows)
    with open(path, "rb") as handle:
        print(hashlib.sha256(handle.read()).hexdigest(), os.path.basename(path), len(rows), "rows")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", default="weekend-box-data")
    out = parser.parse_args().out
    cache = os.path.join(out, "raw")
    os.makedirs(cache, exist_ok=True)

    with ThreadPoolExecutor(8) as pool:
        archives = list(pool.map(lambda name: fetch(name, cache), months()))

    with open(os.path.join(out, "instrument.json"), "w", encoding="ascii") as handle:
        json.dump(INSTRUMENT, handle, indent=2)

    hours = {}
    for body in archives:
        with zipfile.ZipFile(io.BytesIO(body)) as archive:
            text = archive.read(archive.namelist()[0]).decode("ascii")
        for row in csv.reader(io.StringIO(text)):
            if not row or not row[0].isdigit():
                continue
            opened = int(row[0])
            if opened > 10**14:  # Binance switched spot archives to microseconds in 2025
                opened //= 1000
            hours[opened] = row[1:6]

    ordered = sorted(hours)
    gaps = [(a, b) for a, b in zip(ordered, ordered[1:]) if b - a != HOUR]
    print("missing hours:", sum((b - a) // HOUR - 1 for a, b in gaps))
    write(os.path.join(out, "btcusdt-1h.csv"), [[t + HOUR, *hours[t]] for t in ordered])

    days = {}
    for t in ordered:
        days.setdefault(t // DAY, []).append(hours[t])
    daily = []
    for day, rows in sorted(days.items()):
        daily.append([(day + 1) * DAY, rows[0][0], max((r[1] for r in rows), key=Decimal),
                      min((r[2] for r in rows), key=Decimal), rows[-1][3], sum(Decimal(r[4]) for r in rows)])
    write(os.path.join(out, "btcusdt-1d.csv"), daily)


if __name__ == "__main__":
    main()
