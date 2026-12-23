#!/usr/bin/env python3
"""Four-hour spot candles from Binance's public archive, checked against the checksums published beside them.

Standard library only. For each symbol, writes <out>/<symbol>.csv and <out>/<symbol>.json (the instrument). Rows carry
the candle's close time.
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

BASE = "https://data.binance.vision/data/spot/monthly/klines/{0}/4h/{0}-4h-{1}.zip"
STEP = 4 * 3_600_000
MONTHS = [f"{y}-{m:02d}" for y in range(2020, 2027) for m in range(1, 13) if f"{y}-{m:02d}" <= "2026-11"]
SYMBOLS = {"BTCUSDT": ("BTC", 2, 5), "ETHUSDT": ("ETH", 2, 4), "BNBUSDT": ("BNB", 2, 3), "XRPUSDT": ("XRP", 4, 1)}


def month(job):
    url = BASE.format(*job)
    body = urllib.request.urlopen(url, timeout=60).read()
    published = urllib.request.urlopen(url + ".CHECKSUM", timeout=60).read().split()[0].decode()
    if hashlib.sha256(body).hexdigest() != published:
        raise SystemExit(f"checksum mismatch: {url}")
    archive = zipfile.ZipFile(io.BytesIO(body))
    rows = csv.reader(io.TextIOWrapper(archive.open(archive.namelist()[0]), "ascii"))
    return [r[:6] for r in rows if r and r[0].isdigit()]


out = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else "claim-data")
out.mkdir(parents=True, exist_ok=True)
for symbol, (base, price_digits, size_digits) in SYMBOLS.items():
    with ThreadPoolExecutor(8) as pool:
        months = list(pool.map(month, [(symbol, m) for m in MONTHS]))
    candles = {}
    for rows in months:
        for opened, *ohlcv in rows:
            t = int(opened)
            candles[t // 1000 if t > 10**14 else t] = ohlcv  # microseconds since January 2025
    text = "timestamp,open,high,low,close,volume\n" + "".join(
        f"{t + STEP},{','.join(candles[t])}\n" for t in sorted(candles))
    (out / f"{symbol}.csv").write_text(text, "ascii")
    print(hashlib.sha256(text.encode()).hexdigest(), f"{symbol}.csv", len(candles), "rows")
    (out / f"{symbol}.json").write_text(json.dumps({
        "kind": "CurrencyPair", "id": f"bx-market:v2/BINANCE/{symbol}", "rawSymbol": symbol,
        "assetClass": "crypto", "instrumentClass": "spot", "baseCurrency": base, "quoteCurrency": "USDT",
        "pricePrecision": price_digits, "sizePrecision": size_digits, "priceIncrement": f"{10 ** -price_digits:.{price_digits}f}",
        "sizeIncrement": f"{10 ** -size_digits:.{size_digits}f}",
        "makerFee": 0.001, "takerFee": 0.001, "eventTime": 0, "createdTime": 0}, indent=2))
