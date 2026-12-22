"""Build a continuous close-stamped hourly tape. Python 3.9+, standard library."""

import csv
import hashlib
import io
import argparse
import zipfile
from datetime import datetime, timezone
from decimal import Decimal
from pathlib import Path
from urllib.request import urlopen

# Serialized directly so fee rates keep their decimal representation.
INSTRUMENT = """{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/SIM/BTCUSDT",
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
  "createdTime": 0
}
"""

ROOT = Path(__file__).resolve().parent
URL = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/"
HOUR = 3_600_000_000


def micros(year, month):
    return int(datetime(year, month, 1, tzinfo=timezone.utc).timestamp()) * 1_000_000


def build(cache, prior=False):
    cache.mkdir(exist_ok=True, parents=True)
    expected = micros(2024, 1) if prior else micros(2025, 1)
    manifest = "prior.sha256" if prior else "archives.sha256"
    scale = 1000 if prior else 1
    lines = ["timestamp,open,high,low,close,volume"]
    for record in (ROOT / manifest).read_text().splitlines():
        digest, name = record.split()
        archive = cache / name
        if not archive.exists():
            with urlopen(URL + name, timeout=60) as response:
                blob = response.read()
        else:
            blob = archive.read_bytes()
        if hashlib.sha256(blob).hexdigest() != digest:
            raise ValueError("Archive checksum mismatch " + name)
        if not archive.exists():
            archive.write_bytes(blob)
        with zipfile.ZipFile(io.BytesIO(blob)) as z:
            with z.open(name[:-4] + ".csv") as f:
                for row in csv.reader(io.TextIOWrapper(f, encoding="ascii")):
                    if (
                        int(row[0]) * scale != expected
                        or (int(row[6]) + 1) * scale != expected + HOUR
                    ):
                        raise ValueError("Unexpected open or close time " + row[0])
                    o, h, l, c, v = map(Decimal, row[1:6])
                    if not (0 < l <= min(o, c) <= max(o, c) <= h and v >= 0):
                        raise ValueError("Invalid OHLCV " + row[0])
                    expected += HOUR
                    lines.append(",".join([str(expected // 1000), *row[1:6]]))
    if expected != (micros(2025, 1) if prior else micros(2026, 12)):
        raise ValueError("Incomplete history")
    data = ("\n".join(lines) + "\n").encode("ascii")
    target = (
        "9e919de353d21538bad6ff33f8073446c3cb722785f311764a61fea8cea86e77"
        if prior
        else "f370f21a5f4af13b85a808b8f764a3534c55bd53420acb6125b115e4f8041b3e"
    )
    if hashlib.sha256(data).hexdigest() != target:
        raise ValueError("Unexpected normalized data hash")
    Path("midpoint-instrument.json").write_bytes(INSTRUMENT.encode("ascii"))
    Path("prior.csv" if prior else "midpoint.csv").write_bytes(data)
    print(len(lines) - 1, "hourly bars, SHA256", hashlib.sha256(data).hexdigest())


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "cache", nargs="?", type=Path, default=Path("midpoint-archives")
    )
    parser.add_argument("--prior", action="store_true")
    args = parser.parse_args()
    build(args.cache, args.prior)
