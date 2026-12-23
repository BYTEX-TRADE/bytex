#!/usr/bin/env python3
"""USDC/USDT hourly candles from Binance's public archive, checked against the checksums published beside them.

Standard library only. Writes <out>/usdcusdt-1h.csv and <out>/instrument.json. Rows carry the candle's close time.
Binance listed no USDC/USDT market from 26 September 2022 to 11 March 2023, so the archive has a hole there. It is
left as a hole: nothing is filled in.
"""
import csv
import hashlib
import io
import json
import pathlib
import sys
import urllib.error
import urllib.request
import zipfile
from concurrent.futures import ThreadPoolExecutor

BASE = "https://data.binance.vision/data/spot/monthly/klines/USDCUSDT/1h/"
HOUR = 3_600_000
MONTHS = [f"{y}-{m:02d}" for y in range(2020, 2027) for m in range(1, 13) if f"{y}-{m:02d}" <= "2026-11"]


def month(stamp):
    name = f"USDCUSDT-1h-{stamp}.zip"
    try:
        body = urllib.request.urlopen(BASE + name, timeout=60).read()
    except urllib.error.HTTPError as error:
        if error.code == 404:
            return stamp, None
        raise
    published = urllib.request.urlopen(BASE + name + ".CHECKSUM", timeout=60).read().split()[0].decode()
    if hashlib.sha256(body).hexdigest() != published:
        raise SystemExit(f"checksum mismatch: {name}")
    archive = zipfile.ZipFile(io.BytesIO(body))
    rows = csv.reader(io.TextIOWrapper(archive.open(archive.namelist()[0]), "ascii"))
    return stamp, [r[:6] for r in rows if r and r[0].isdigit()]


out = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else "back-to-par-data")
out.mkdir(parents=True, exist_ok=True)
with ThreadPoolExecutor(8) as pool:
    months = list(pool.map(month, MONTHS))
print("months without a file:", ", ".join(s for s, rows in months if rows is None) or "none")

candles = {}
for _, rows in months:
    for opened, *ohlcv in rows or []:
        t = int(opened)
        candles[t // 1000 if t > 10**14 else t] = ohlcv  # microseconds since January 2025
text = "timestamp,open,high,low,close,volume\n" + "".join(
    f"{t + HOUR},{','.join(candles[t])}\n" for t in sorted(candles))
(out / "usdcusdt-1h.csv").write_text(text, "ascii")
print(hashlib.sha256(text.encode()).hexdigest(), "usdcusdt-1h.csv", len(candles), "rows")

(out / "instrument.json").write_text(json.dumps({
    "kind": "CurrencyPair", "id": "bx-market:v2/BINANCE/USDCUSDT", "rawSymbol": "USDCUSDT",
    "assetClass": "crypto", "instrumentClass": "spot", "baseCurrency": "USDC", "quoteCurrency": "USDT",
    "pricePrecision": 5, "sizePrecision": 0, "priceIncrement": "0.00001", "sizeIncrement": "1",
    "makerFee": 0.001, "takerFee": 0.001, "eventTime": 0, "createdTime": 0}, indent=2))
