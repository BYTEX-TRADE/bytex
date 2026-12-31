#!/usr/bin/env python3
"""Fetch the exact BTCUSDT 1h candles this backtest runs on.

Source: Binance's public archive (data.binance.vision), monthly spot klines,
January 2023 through December 2025. No account or API key is needed. Every
archive is verified against the SHA-256 checksum Binance publishes beside it
before any row is used, so a reviewer either gets bit-identical input or a
loud failure.

Writes into --out (default ./quiet-stretch-fade-data):
  btcusdt-1h.csv   timestamp,open,high,low,close,volume
  instrument.json  BTCUSDT definition for `bytex catalog add-instrument`
  raw/             the downloaded archives and their checksum files (cache)

Timestamps are stamped at the candle's close boundary (open time + 1 hour),
because the engine treats a bar's timestamp as the moment the bar is known.
Standard library only.
"""
import argparse
import csv
import hashlib
import io
import json
import os
import sys
import urllib.request
import zipfile

ARCHIVE = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/"
FIRST_YEAR, FIRST_MONTH = 2023, 1
LAST_YEAR, LAST_MONTH = 2025, 12
HOUR_MS = 3_600_000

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
    "minQuantity": "0.00001",
    "makerFee": 0.001,
    "takerFee": 0.001,
    "eventTime": 0,
    "createdTime": 0,
}


def month_names():
    year, month = FIRST_YEAR, FIRST_MONTH
    while (year, month) <= (LAST_YEAR, LAST_MONTH):
        yield "BTCUSDT-1h-%04d-%02d.zip" % (year, month)
        month += 1
        if month > 12:
            year, month = year + 1, 1


def download(cache_dir, name):
    """Return the archive bytes, from cache when present, checksum-verified."""
    paths = {}
    for item in (name, name + ".CHECKSUM"):
        path = os.path.join(cache_dir, item)
        if not os.path.exists(path):
            with urllib.request.urlopen(ARCHIVE + item, timeout=60) as reply:
                body = reply.read()
            with open(path + ".part", "wb") as handle:
                handle.write(body)
            os.replace(path + ".part", path)
        paths[item] = path
    with open(paths[name], "rb") as handle:
        body = handle.read()
    with open(paths[name + ".CHECKSUM"], encoding="ascii") as handle:
        published = handle.read().split()[0].lower()
    actual = hashlib.sha256(body).hexdigest()
    if actual != published:
        sys.exit("checksum mismatch for %s: got %s, Binance publishes %s"
                 % (name, actual, published))
    return body


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--out", default="quiet-stretch-fade-data")
    out = parser.parse_args().out
    cache = os.path.join(out, "raw")
    os.makedirs(cache, exist_ok=True)

    rows = {}
    for name in month_names():
        body = download(cache, name)
        with zipfile.ZipFile(io.BytesIO(body)) as archive:
            text = archive.read(archive.namelist()[0]).decode("ascii")
        for row in csv.reader(io.StringIO(text)):
            if not row or not row[0].isdigit():
                continue  # header row in newer archives
            opened = int(row[0])
            if opened > 10 ** 14:  # spot archives switched to microseconds in 2025
                opened //= 1000
            rows[opened] = row[1:6]  # open, high, low, close, volume

    ordered = sorted(rows)
    missing = sum((b - a) // HOUR_MS - 1
                  for a, b in zip(ordered, ordered[1:]) if b - a != HOUR_MS)
    print("candles: %d, missing hours inside the range: %d" % (len(ordered), missing))

    csv_path = os.path.join(out, "btcusdt-1h.csv")
    with open(csv_path, "w", newline="", encoding="ascii") as handle:
        writer = csv.writer(handle, lineterminator="\n")
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for opened in ordered:
            writer.writerow([opened + HOUR_MS] + rows[opened])
    with open(csv_path, "rb") as handle:
        print(hashlib.sha256(handle.read()).hexdigest(), "btcusdt-1h.csv")

    with open(os.path.join(out, "instrument.json"), "w", encoding="ascii") as handle:
        json.dump(INSTRUMENT, handle, indent=2)
        handle.write("\n")
    print("wrote", csv_path, "and", os.path.join(out, "instrument.json"))


if __name__ == "__main__":
    main()
