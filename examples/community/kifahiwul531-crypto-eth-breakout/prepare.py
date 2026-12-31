"""Verify Binance Vision's 2025 ETHUSDT spot archives and prepare the BYTEX catalog inputs."""

import argparse
import csv
import hashlib
import io
import time
from calendar import monthrange, timegm
from decimal import Decimal
from http.client import IncompleteRead
from pathlib import Path
from urllib.request import urlopen
from zipfile import ZipFile

SOURCE = "https://data.binance.vision/data/spot/monthly/klines/ETHUSDT/4h/"
INTERVAL_US = 4 * 60 * 60 * 1_000_000
WORK = Path("data/eth-breakout-2025")

# Keep the instrument and order increments fixed across replays. Preserve full bar volume.
INSTRUMENT = """{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/BINANCE/ETHUSDT",
  "rawSymbol": "ETHUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "baseCurrency": "ETH",
  "quoteCurrency": "USDT",
  "pricePrecision": 2,
  "priceIncrement": "0.01",
  "sizePrecision": 8,
  "sizeIncrement": "0.00010000",
  "minQuantity": "0.00010000",
  "minNotional": "5 USDT",
  "makerFee": 0.001,
  "takerFee": 0.001
}
"""


def download(name):
    for attempt in range(5):
        try:
            with urlopen(SOURCE + name, timeout=30) as response:
                return response.read()
        except (OSError, IncompleteRead) as error:
            if attempt == 4:
                raise SystemExit(f"Could not download {name}: {error}") from error
            time.sleep(2 ** attempt)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archives", type=Path, help="read the 12 ZIPs here instead of downloading")
    args = parser.parse_args()
    manifest = Path(__file__).with_name("SHA256SUMS").read_text(encoding="ascii").splitlines()
    if len(manifest) != 12:
        raise ValueError("Expected one SHA-256 per month of 2025")

    output = io.StringIO()
    writer = csv.writer(output, lineterminator="\n")
    writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    next_open = timegm((2025, 1, 1, 0, 0, 0)) * 1_000_000
    count = 0
    for month, line in enumerate(manifest, 1):
        stem = f"ETHUSDT-4h-2025-{month:02d}"
        digest, name = line.split()
        if name != stem + ".zip":
            raise ValueError(f"Expected {stem}.zip in SHA256SUMS")
        raw = (args.archives / name).read_bytes() if args.archives else download(name)
        if hashlib.sha256(raw).hexdigest() != digest:
            raise ValueError(f"SHA-256 mismatch for {name}")

        with ZipFile(io.BytesIO(raw)) as archive:
            rows = list(csv.reader(archive.read(stem + ".csv").decode("ascii").splitlines()))
        if len(rows) != 6 * monthrange(2025, month)[1]:
            raise ValueError(f"Unexpected bar count in {name}")
        for i, row in enumerate(rows, 1):
            close_us = next_open + INTERVAL_US - 1
            if len(row) != 12 or int(row[0]) != next_open or int(row[6]) != close_us:
                raise ValueError(f"Unexpected timestamps or columns in {name}, row {i}")
            opening, high, low, close, volume = map(Decimal, row[1:6])
            if not (0 < low <= min(opening, close) <= max(opening, close) <= high and volume > 0):
                raise ValueError(f"Invalid OHLCV in {name}, row {i}")
            # Binance column 7 is the inclusive close time in microseconds.
            writer.writerow([row[6], *row[1:6]])
            next_open += INTERVAL_US
            count += 1
        print(f"Verified {name} ({len(rows)} bars)")

    data = output.getvalue().encode("ascii")
    WORK.mkdir(parents=True, exist_ok=True)
    (WORK / "instrument.json").write_bytes(INSTRUMENT.encode("ascii"))
    (WORK / "bars.csv").write_bytes(data)
    print(f"{count} bars in {WORK / 'bars.csv'}, SHA-256 {hashlib.sha256(data).hexdigest()}")


if __name__ == "__main__":
    main()
