#!/usr/bin/env python3
"""Hourly spot candles from Binance's public archive, checked against the checksums published beside them.

Standard library only. Writes <out>/BTCUSDT.csv (close-time stamps) and <out>/BTCUSDT.json (the instrument).
"""
import csv
import hashlib
import io
import json
import pathlib
import sys
import urllib.request
import zipfile
from concurrent.futures import ThreadPoolExecutor

BASE = "https://data.binance.vision/data/spot/monthly/klines/{0}/1h/{0}-1h-{1}.zip"
STEP = 3_600_000
MONTHS = [f"{y}-{m:02d}" for y in range(2024, 2026) for m in range(1, 13) if f"{y}-{m:02d}" <= "2025-12"]
SYMBOL = "BTCUSDT"


def month(name):
    url = BASE.format(SYMBOL, name)
    body = urllib.request.urlopen(url, timeout=60).read()
    published = urllib.request.urlopen(url + ".CHECKSUM", timeout=60).read().split()[0].decode()
    if hashlib.sha256(body).hexdigest() != published:
        raise SystemExit(f"checksum mismatch: {url}")
    archive = zipfile.ZipFile(io.BytesIO(body))
    rows = csv.reader(io.TextIOWrapper(archive.open(archive.namelist()[0]), "ascii"))
    return [r[:6] for r in rows if r and r[0].isdigit()]


out = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else "algo-guard-data")
out.mkdir(parents=True, exist_ok=True)
with ThreadPoolExecutor(8) as pool:
    months = list(pool.map(month, MONTHS))
candles = {}
for rows in months:
    for opened, *ohlcv in rows:
        t = int(opened)
        candles[t // 1000 if t > 10**14 else t] = ohlcv  # microseconds since January 2025
text = "timestamp,open,high,low,close,volume\n" + "".join(f"{t + STEP},{','.join(candles[t])}\n" for t in sorted(candles))
(out / f"{SYMBOL}.csv").write_text(text, "ascii")
print(hashlib.sha256(text.encode()).hexdigest(), f"{SYMBOL}.csv", len(candles), "rows")
(out / f"{SYMBOL}.json").write_text(json.dumps({
    "kind": "CurrencyPair", "id": f"bx-market:v2/BINANCE/{SYMBOL}", "rawSymbol": SYMBOL,
    "assetClass": "crypto", "instrumentClass": "spot", "baseCurrency": "BTC", "quoteCurrency": "USDT",
    "pricePrecision": 2, "sizePrecision": 5, "priceIncrement": "0.01", "sizeIncrement": "0.00001",
    "makerFee": 0.001, "takerFee": 0.001, "eventTime": 0, "createdTime": 0}, indent=2))
