"""Downloads the BTCUSDT hourly candles used by this entry, and writes one CSV and the instrument definition.

Source: https://data.binance.vision (public, no key). Every monthly archive is checked against the
SHA-256 file Binance publishes next to it. 
Usage: python prepare.py <download-dir> <output.csv> <instrument.json>
"""
import csv, hashlib, io, json, sys, time, urllib.request, zipfile
from pathlib import Path

BASE = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/"
FIRST, LAST = (2020, 1), (2026, 11)

# Binance's spot definition, read on 2026-12-26 with "bytex catalog fetch-instruments".
INSTRUMENT = {
    "kind": "CurrencyPair",
    "id": "bx-market:v2/BINANCE/BTCUSDT",
    "rawSymbol": "BTCUSDT",
    "assetClass": "crypto",
    "instrumentClass": "spot",
    "quoteCurrency": "USDT",
    "baseCurrency": "BTC",
    "settlementCurrency": "USDT",
    "isInverse": False,
    "pricePrecision": 2,
    "sizePrecision": 5,
    "priceIncrement": "0.01",
    "sizeIncrement": "0.00001",
    "multiplier": "1",
    "lotSize": "0.00001",
    "maxQuantity": "9000.00000",
    "minQuantity": "0.00001",
    "maxNotional": "9000000.00000000 USDT",
    "minNotional": "5.00000000 USDT",
    "maxPrice": "1000000.00",
    "minPrice": "0.01",
    "marginInit": 0,
    "marginMaint": 0,
    "marginSource": "notMargined",
    "makerFee": 0.001,
    "takerFee": 0.001,
    "eventTime": 1577836800000000000,
    "createdTime": 1577836800000000000
}


def get(url):
    for attempt in range(6):
        try:
            with urllib.request.urlopen(url, timeout=60) as response:
                return response.read()
        except OSError:
            if attempt == 5:
                raise
            time.sleep(1 + attempt)


def main(folder, output, instrument):
    folder = Path(folder)
    folder.mkdir(parents=True, exist_ok=True)
    Path(instrument).write_text(json.dumps(INSTRUMENT, indent=2) + "\n")
    rows, (year, month) = [], FIRST
    while (year, month) <= LAST:
        name = f"BTCUSDT-1h-{year}-{month:02d}.zip"
        path, check = folder / name, folder / (name + ".CHECKSUM")
        if not check.exists():
            check.write_bytes(get(BASE + check.name))
        expected = check.read_text().split()[0]
        if not path.exists() or hashlib.sha256(path.read_bytes()).hexdigest() != expected:
            path.write_bytes(get(BASE + name))
        if hashlib.sha256(path.read_bytes()).hexdigest() != expected:
            raise SystemExit(f"{name} does not match its published checksum")
        with zipfile.ZipFile(path) as archive:
            text = io.TextIOWrapper(archive.open(archive.namelist()[0]), encoding="ascii")
            for row in csv.reader(text):
                if row[0].isdigit():
                    opened = int(row[0])
                    opened //= 1000 if opened > 10**14 else 1  # microseconds since 2025
                    rows.append((opened + 3_600_000, *row[1:6]))  # the engine stamps a bar at its close
        year, month = (year + 1, 1) if month == 12 else (year, month + 1)
    if any(b[0] <= a[0] for a, b in zip(rows, rows[1:])):
        raise SystemExit("candles are not in time order")
    with open(output, "w", newline="\n") as out:
        out.write("timestamp,open,high,low,close,volume\n")
        out.writelines(",".join(map(str, row)) + "\n" for row in rows)
    print(f"{len(rows)} candles, sha256 {hashlib.sha256(Path(output).read_bytes()).hexdigest()}")


if __name__ == "__main__":
    main(*sys.argv[1:4])
