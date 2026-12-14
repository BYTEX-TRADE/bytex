"""Download the candles this strategy was tested on and write them as engine-ready CSV.

Usage: python3 fetch_data.py <output-directory>

Standard library only. Every archive is checked against the checksum Binance publishes beside it, and each
finished CSV against the checksum of the file the submitted result was produced from.
"""

import hashlib
import io
import json
import pathlib
import sys
import urllib.request
import zipfile

SOURCE = "https://data.binance.vision/data/spot/monthly/klines"
MONTHS = [f"{year}-{month:02d}" for year in (2023, 2024, 2025) for month in range(1, 13)]
FOUR_HOURS_MS = 4 * 60 * 60 * 1000

MARKETS = {
    "BTCUSDT": {"base": "BTC", "size_precision": 5, "size_step": "0.00001", "sha256": "ceb4d2af21e330eb4782745f2c2b715f22147bcec833e67de87218e0fa005586"},
    "ETHUSDT": {"base": "ETH", "size_precision": 4, "size_step": "0.0001", "sha256": "520e29d329acfd57dd42a3fc8db1c0b780f3bf43ea972a3fd3fde516e0dcd9d5"},
}


def download(url):
    with urllib.request.urlopen(url, timeout=60) as response:
        return response.read()


def candles(symbol):
    for month in MONTHS:
        url = f"{SOURCE}/{symbol}/4h/{symbol}-4h-{month}.zip"
        archive = download(url)
        published = download(url + ".CHECKSUM").decode().split()[0]
        if hashlib.sha256(archive).hexdigest() != published:
            sys.exit(f"{url} does not match its published checksum")

        with zipfile.ZipFile(io.BytesIO(archive)) as zipped:
            lines = zipped.read(zipped.namelist()[0]).decode().splitlines()

        for line in lines:
            opened, *prices_and_volume = line.split(",")[:6]
            if not opened.isdigit():
                continue

            # The archives switch from milliseconds to microseconds in January 2025.
            opened_ms = int(opened) // 1000 if len(opened) > 13 else int(opened)

            # A candle is stamped with the moment it closed, because that is when a strategy can know it.
            yield ",".join([str(opened_ms + FOUR_HOURS_MS), *prices_and_volume])


def instrument(symbol, market):
    return {
        "kind": "CurrencyPair",
        "id": f"bx-market:v2/BINANCE/{symbol}",
        "rawSymbol": symbol,
        "assetClass": "crypto",
        "instrumentClass": "spot",
        "quoteCurrency": "USDT",
        "baseCurrency": market["base"],
        "pricePrecision": 2,
        "sizePrecision": market["size_precision"],
        "priceIncrement": "0.01",
        "sizeIncrement": market["size_step"],
        "minQuantity": market["size_step"],
        "makerFee": 0.001,
        "takerFee": 0.001,
    }


def main():
    if len(sys.argv) != 2:
        sys.exit(__doc__)

    output = pathlib.Path(sys.argv[1])
    output.mkdir(parents=True, exist_ok=True)
    for symbol, market in MARKETS.items():
        rows = ["timestamp,open,high,low,close,volume", *candles(symbol)]
        content = ("\n".join(rows) + "\n").encode()
        (output / f"{symbol}-4h.csv").write_bytes(content)
        (output / f"{symbol}.json").write_text(json.dumps(instrument(symbol, market), indent=2) + "\n")

        digest = hashlib.sha256(content).hexdigest()
        if digest != market["sha256"]:
            sys.exit(f"{symbol}-4h.csv is {digest}, not the {market['sha256']} the submitted result was run on")
        print(f"{symbol}: {len(rows) - 1} candles, checksum matches")


if __name__ == "__main__":
    main()
