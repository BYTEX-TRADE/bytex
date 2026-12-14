# SPDX-License-Identifier: Apache-2.0
"""Fetch and validate the four public inputs. Run in an empty working directory."""
import csv
import hashlib
import json
from decimal import Decimal
from pathlib import Path
from time import sleep
from urllib.error import URLError
from urllib.parse import urlencode
from urllib.request import urlopen

START, END = 1704067200000, 1767225600000
BAR = 14_400_000
EXPECTED = {
    "ETHUSDT-4h.csv": "eee70e16ec4ed6678b7a33271dbbd62cb2afb13cdb380c061b3f6da5bcb0a25c",
    "ETHUSDT-8h.csv": "7b8cb3618f23714c9062cf6cd924798b3bad93861f7676d26cd996c83dea2b17",
    "BTCUSDT-4h.csv": "60d6ca9f12ed20f153c96ce7a01c33500d57858fe7509b133b6c23615bf4b7a4",
    "BTCUSDT-8h.csv": "eb3bdafe36399e7495d7a7ebed66cb221b4f100f516fa17fa14ad8d679b7fb95",
}


def fetch(endpoint, **params):
    url = "https://fapi.binance.com/fapi/v1/" + endpoint + "?" + urlencode(params)
    for attempt in range(4):
        try:
            with urlopen(url, timeout=60) as response:
                return json.load(response, parse_float=Decimal)
        except URLError:
            if attempt == 3:
                raise
            sleep(2 ** attempt)


def candles(symbol):
    cursor = START
    while cursor < END:
        page = fetch("klines", symbol=symbol, interval="4h", limit=1000,
                     startTime=cursor, endTime=min(END, cursor + 1000 * BAR) - 1)
        if not page:
            raise ValueError(f"Missing {symbol} kline at {cursor}")
        for k in page:
            if k[0] != cursor or k[6] != cursor + BAR - 1 or cursor >= END:
                raise ValueError((symbol, cursor, k))
            o, h, low, c, v = map(Decimal, k[1:6])
            if not (0 < low <= min(o, c) <= max(o, c) <= h and v > 0):
                raise ValueError((symbol, k))
            yield k[6], *k[1:6]
            cursor += BAR


def funding(symbol):
    # Some fundingTime values have a millisecond offset. Keep the actual time.
    cursor = START
    for begin in range(START, END, 1000 * 2 * BAR):
        stop = min(END, begin + 1000 * 2 * BAR)
        for row in fetch("fundingRate", symbol=symbol, limit=1000,
                         startTime=begin, endTime=stop - 1):
            t = row["fundingTime"]
            if row["symbol"] != symbol or not cursor <= t < cursor + 60_000:
                raise ValueError((symbol, cursor, row))
            yield t, row["fundingRate"]
            cursor += 2 * BAR
    if cursor != END:
        raise ValueError(f"Missing {symbol} funding at {cursor}")


def save(name, header, data):
    path = Path(name)
    with path.open("w", encoding="ascii", newline="") as output:
        writer = csv.writer(output, lineterminator="\n")
        writer.writerow(header.split())
        writer.writerows(data)
    digest = hashlib.sha256(path.read_bytes()).hexdigest()
    print(name, len(data), digest, flush=True)
    if digest != EXPECTED[name]:
        raise ValueError(f"Unexpected input digest for {name}")


for market in ("ETHUSDT", "BTCUSDT"):
    save(market + "-4h.csv", "timestamp open high low close volume", list(candles(market)))
    save(market + "-8h.csv", "timestamp rate", list(funding(market)))
