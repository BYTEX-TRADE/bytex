#!/usr/bin/env python3
"""Download ten public Binance spot markets as four-hour candles, check them and build the Engine catalog.

Standard library only, no account or key. Every archive is checked against Binance's own checksum and every
finished file against checksums.txt.
"""

import argparse
import csv
import hashlib
import io
import json
import subprocess
import sys
import time
import urllib.error
import urllib.request
import zipfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
ARCHIVE = "https://data.binance.vision/data/spot"
FOUR_HOURS = 14_400_000
FIRST, LAST = (2020, 5), (2026, 11)
# Coin: price decimals and size decimals. The coins are the ten largest by May 2020 volume (see README).
COINS = {
    "ETH": (2, 4), "BNB": (4, 3), "BCH": (2, 3), "LINK": (4, 2), "XRP": (5, 1),
    "EOS": (4, 1), "ADA": (5, 1), "LTC": (2, 3), "ETC": (4, 2), "BTC": (2, 5),
}  # fmt: skip
MAKER, TAKER = "0.001", "0.0015"  # Binance's 0.10%, plus 0.05% slippage on the exit


def fetch(url):
    for attempt in range(6):
        try:
            request = urllib.request.Request(url, headers={"User-Agent": "bytex-example/1"})
            with urllib.request.urlopen(request, timeout=30) as response:
                return response.read()
        except urllib.error.HTTPError as error:
            if error.code == 404:
                return None
            if attempt == 5:
                raise
        except OSError:
            if attempt == 5:
                raise
        time.sleep(2**attempt)


def months():
    year, month = FIRST
    while (year, month) <= LAST:
        yield f"{year}-{month:02d}"
        year, month = (year, month + 1) if month < 12 else (year + 1, 1)


def candles(job):
    symbol, date = job  # a month (2026-11) or a day (2026-12-01)
    name = f"{symbol}-4h-{date}.zip"
    url = f"{ARCHIVE}/{'daily' if len(date) == 10 else 'monthly'}/klines/{symbol}/4h/{name}"
    body = fetch(url)
    if body is None:
        return []  # not listed that month; checksums.txt catches anything missing by accident
    if hashlib.sha256(body).hexdigest() != fetch(url + ".CHECKSUM").decode().split()[0]:
        sys.exit(f"{name} does not match Binance's own checksum")
    out = []
    with zipfile.ZipFile(io.BytesIO(body)) as archive:
        for row in csv.reader(io.TextIOWrapper(archive.open(archive.namelist()[0]))):
            if row[0].isdigit() and float(row[5]) > 0:
                opened = int(row[0])
                opened = opened // 1000 if opened > 10**14 else opened  # microseconds since 2025
                out.append((opened + FOUR_HOURS, *row[1:6]))  # the Engine stamps a candle with its close
    return out


def instrument(coin, price, size):
    step = lambda digits: f"{10**-digits:.{digits}f}"
    return {
        "kind": "CurrencyPair", "id": f"bx-market:v2/BINANCE/{coin}USDT", "rawSymbol": f"{coin}USDT",
        "assetClass": "crypto", "instrumentClass": "spot", "baseCurrency": coin, "quoteCurrency": "USDT",
        "settlementCurrency": "USDT", "isInverse": False,
        "currencyDefinitions": {coin: {"precision": 8, "isoCode": 0, "name": coin, "type": "crypto"}},
        "pricePrecision": price, "sizePrecision": size, "priceIncrement": step(price), "sizeIncrement": step(size),
        "multiplier": "1", "lotSize": step(size), "minQuantity": step(size), "minNotional": "5 USDT",
        "marginInit": 0, "marginMaint": 0, "marginSource": "unrecorded",
        "makerFee": float(MAKER), "takerFee": float(TAKER), "eventTime": 0, "createdTime": 0,
    }  # fmt: skip


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--out", type=Path, default=Path("artifacts/panic-bids"))
    cli.add_argument("--write-checksums", action="store_true", help="record new hashes instead of checking them")
    args = cli.parse_args()
    out = args.out.resolve()
    if (out / "catalog").exists():
        sys.exit(f"{out / 'catalog'} exists already. Remove it or pass another --out.")
    out.mkdir(parents=True, exist_ok=True)

    jobs = [(f"{coin}USDT", month) for coin in COINS for month in months()]
    with ThreadPoolExecutor(16) as pool:
        parts = list(pool.map(candles, jobs))
    hashes = {}
    for coin in COINS:
        rows = [row for (symbol, _), part in zip(jobs, parts) if symbol == f"{coin}USDT" for row in part]
        text = "timestamp,open,high,low,close,volume\n" + "".join(",".join(map(str, row)) + "\n" for row in rows)
        (out / f"{coin}.csv").write_bytes(text.encode())
        hashes[f"{coin}.csv"] = hashlib.sha256(text.encode()).hexdigest()
    known, lines = HERE / "checksums.txt", "".join(f"{value}  {name}\n" for name, value in hashes.items())
    if args.write_checksums:
        known.write_bytes(lines.encode())
    same = known.read_text().splitlines()
    changed = [coin for coin in COINS if f"{hashes[f'{coin}.csv']}  {coin}.csv" not in same]
    print(f"{sum(map(len, parts))} candles of {len(COINS)} coins, {'some have changed' if changed else 'checksums match'}")

    subprocess.run(["dotnet", "build", str(ROOT / "src/Bytex.Cli"), "-c", "Release", "-v", "q", "--nologo"], check=True)
    cli_dll = next((ROOT / "src/Bytex.Cli/bin/Release").glob("net*/bytex.dll"))
    bytex = lambda *command: subprocess.run(
        ["dotnet", str(cli_dll), "--log-level", "Warning", "catalog", *command], check=True, stdout=subprocess.DEVNULL
    )
    catalog = str(out / "catalog")
    for coin, (price, size) in COINS.items():
        definition = out / f"{coin}.json"
        definition.write_text(json.dumps(instrument(coin, price, size), indent=2))
        bytex("add-instrument", "--path", catalog, "--file", str(definition))
        bytex("import-csv", "--path", catalog, "--file", str(out / f"{coin}.csv"), "--kind", "bars",
              "--instrument", f"bx-market:v2/BINANCE/{coin}USDT", "--candle-series",
              f"bx-candle:v2/BINANCE/{coin}USDT/hour/4/last/provider", "--timestamp-format", "unix_ms")  # fmt: skip
    if changed:
        print(f"Binance has changed its candles of {', '.join(changed)} since this entry was run, so your result may differ. audit.py compares the two.")
    print(f"Catalog ready: {catalog}")


if __name__ == "__main__":
    main()
