#!/usr/bin/env python3
"""Downloads Binance's public BTCUSDT 3-minute spot klines and writes them as one file of derived prints.

A derived print is NOT a real trade. It is one row per kline: time = kline close, price = kline close,
size = the kline's whole base volume. The Engine builds value bars from trades only, so this is the input it needs.

Usage: python3 prepare_data.py --out data/dollar-clock
Standard library only. Every monthly zip is checked against the SHA-256 that Binance publishes beside it, and the finished
prints.csv against PRINTS_SHA256, the file every committed figure was computed from. Exits 1 if it differs.
"""
import argparse
import csv
import hashlib
import io
import sys
import time
import urllib.request
import zipfile
from decimal import Decimal
from pathlib import Path

BASE = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/3m/"
FIRST, LAST = (2024, 6), (2026, 11)
STEP_US = 180_000_000
PRINTS_SHA256 = "f081cf69d8212175b085685be06d776b6ca34e3b247fc3af0955388be4043f90"  # also in README.md
CENT, LOT = Decimal("0.01"), Decimal("0.00001")  # price and size increments of the instrument below

# Written to <out>/instrument.json for `catalog add-instrument`. It is not a file of its own in this directory because the
# repository's ShippedExampleTests read every JSON file under examples/ as a configuration, a document or a result.
INSTRUMENT = """{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/BINANCE/BTCUSDT",
  "rawSymbol": "BTCUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "quoteCurrency": "USDT",
  "baseCurrency": "BTC",
  "settlementCurrency": "USDT",
  "isInverse": false,
  "pricePrecision": 2,
  "sizePrecision": 5,
  "priceIncrement": "0.01",
  "sizeIncrement": "0.00001",
  "minQuantity": "0.00001",
  "minNotional": "5 USDT",
  "marginInit": 0,
  "marginMaint": 0,
  "makerFee": 0.001,
  "takerFee": 0.001,
  "eventTime": 0,
  "createdTime": 0
}
"""


def months():
    year, month = FIRST
    while (year, month) <= LAST:
        yield f"{year}-{month:02d}"
        year, month = (year + 1, 1) if month == 12 else (year, month + 1)


def fetch(url):
    for attempt in range(4):
        try:
            with urllib.request.urlopen(url, timeout=60) as response:
                return response.read()
        except OSError as error:
            if attempt == 3:
                sys.exit(f"cannot download {url}: {error}")
            time.sleep(2 ** attempt)


def to_microseconds(text):
    """Binance switched its spot files from milliseconds (13 digits) to microseconds (16 digits) in January 2025."""
    if len(text) == 16:
        return int(text)
    if len(text) == 13:
        return int(text) * 1000
    sys.exit(f"unexpected timestamp {text!r}")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--out", required=True, type=Path)
    out = parser.parse_args().out
    zips = out / "zips"
    zips.mkdir(parents=True, exist_ok=True)
    (out / "instrument.json").write_text(INSTRUMENT)

    klines = dropped = rounded = missing = files = size = 0
    previous = None
    target = out / "prints.csv"
    draft = out / "prints.csv.part"  # becomes prints.csv only if the checksum is right
    with open(draft, "w", newline="") as handle:
        writer = csv.writer(handle, lineterminator="\n")
        writer.writerow(["timestamp", "price", "size", "side", "trade_id"])
        for month in months():
            name = f"BTCUSDT-3m-{month}.zip"
            wanted = fetch(BASE + name + ".CHECKSUM").decode().split()[0]
            path = zips / name
            data = path.read_bytes() if path.exists() else b""
            if hashlib.sha256(data).hexdigest() != wanted:
                data = fetch(BASE + name)
                if hashlib.sha256(data).hexdigest() != wanted:
                    sys.exit(f"SHA-256 mismatch for {name}")
                path.write_bytes(data)
            files, size = files + 1, size + len(data)
            with zipfile.ZipFile(io.BytesIO(data)) as archive:
                text = archive.read(archive.namelist()[0]).decode()
            for row in csv.reader(io.StringIO(text)):
                if not row or not row[0].isdigit():
                    continue
                opened = to_microseconds(row[0])
                if previous is not None:
                    if opened <= previous:
                        sys.exit(f"{name}: klines out of order at {opened}")
                    missing += (opened - previous) // STEP_US - 1
                if to_microseconds(row[6]) // 1000 != (opened + STEP_US - 1) // 1000:
                    sys.exit(f"{name}: kline at {opened} does not close three minutes later")
                previous = opened
                klines += 1
                if Decimal(row[5]) == 0:
                    dropped += 1
                    continue
                price, volume = Decimal(row[4]), Decimal(row[5])
                if price != price.quantize(CENT):
                    sys.exit(f"{name}: price {price} is not in whole cents")
                size_out = volume.quantize(LOT)  # half to even, which is what the Engine's import would do
                rounded += size_out != volume
                # The last microsecond of the kline, whichever unit the file used.
                writer.writerow([opened + STEP_US - 1, price.quantize(CENT), size_out, "NONE", f"k{opened}"])

    digest = hashlib.sha256(draft.read_bytes()).hexdigest()
    print(f"{files} files, {size} bytes, every SHA-256 matches Binance's")
    print(f"{klines} klines, {missing} missing at the source, {dropped} without volume (no print written), "
          f"{rounded} volumes rounded to 0.00001 BTC")
    if digest != PRINTS_SHA256:
        sys.exit(f"SHA-256 of the prints is {digest}, expected {PRINTS_SHA256}. The upstream data changed: Binance's files are no longer "
                 f"the ones the committed results were computed from. The new prints are in {draft} and were not installed as {target.name}.")
    draft.replace(target)
    print(f"{digest} {target.name} {klines - dropped} rows")


if __name__ == "__main__":
    main()
