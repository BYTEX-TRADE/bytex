#!/usr/bin/env python3
"""Download the daily ETHUSDT and BTCUSDT spot candles this strategy is tested on.

Standard library only. Source: Binance's public archive (data.binance.vision), monthly
1d spot klines, January 2019 to November 2026. Every archive is checked against the
SHA-256 Binance publishes beside it before it is used.

Writes, under --out:
  ethusdt-1d.csv, btcusdt-1d.csv   timestamp,open,high,low,close,volume
  eth-instrument.json, btc-instrument.json

A row is stamped with the candle's CLOSE time (open time + 1 day, in ms), because the
engine treats a bar's timestamp as the moment the bar is known. Binance moved its spot
archives to microsecond timestamps in 2025; those are converted back to milliseconds.
"""
import argparse, csv, hashlib, io, json, os, urllib.request, zipfile

ARCHIVE = "https://data.binance.vision/data/spot/monthly/klines/{sym}/1d/{sym}-1d-{y}-{m:02d}.zip"
FIRST, LAST = (2019, 1), (2026, 11)
DAY_MS = 86_400_000

def instrument(base, price_inc, size_inc, price_prec, size_prec):
    return {
        "kind": "CurrencyPair", "id": f"bx-market:v2/BINANCE/{base}USDT", "rawSymbol": f"{base}USDT",
        "assetClass": "crypto", "instrumentClass": "spot", "quoteCurrency": "USDT", "baseCurrency": base,
        "pricePrecision": price_prec, "sizePrecision": size_prec,
        "priceIncrement": price_inc, "sizeIncrement": size_inc,
        "makerFee": 0.001, "takerFee": 0.001, "eventTime": 0, "createdTime": 0,
    }

def months():
    y, m = FIRST
    while (y, m) <= LAST:
        yield y, m
        y, m = (y, m + 1) if m < 12 else (y + 1, 1)

def get(url, path):
    if not os.path.exists(path):
        with urllib.request.urlopen(url, timeout=60) as r:
            body = r.read()
        with open(path + ".part", "wb") as f:
            f.write(body)
        os.replace(path + ".part", path)
    with open(path, "rb") as f:
        return f.read()

def candles(sym, cache):
    rows = {}
    for y, m in months():
        url = ARCHIVE.format(sym=sym, y=y, m=m)
        name = os.path.join(cache, os.path.basename(url))
        body = get(url, name)
        expected = get(url + ".CHECKSUM", name + ".CHECKSUM").decode("ascii").split()[0]
        if hashlib.sha256(body).hexdigest() != expected:
            raise SystemExit(f"checksum mismatch: {os.path.basename(url)}")
        with zipfile.ZipFile(io.BytesIO(body)) as z:
            text = z.read(z.namelist()[0]).decode("ascii")
        for row in csv.reader(io.StringIO(text)):
            if not row or not row[0].isdigit():
                continue
            opened = int(row[0])
            if opened > 10**14:
                opened //= 1000
            rows[opened] = row[1:6]
    ordered = sorted(rows)
    gaps = sum(1 for a, b in zip(ordered, ordered[1:]) if b - a != DAY_MS)
    if gaps:
        raise SystemExit(f"{sym}: {gaps} gaps in the daily series")
    return [[t + DAY_MS, *rows[t]] for t in ordered]

def write(path, rows):
    with open(path, "w", newline="", encoding="ascii") as f:
        w = csv.writer(f, lineterminator="\n")
        w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        w.writerows(rows)
    with open(path, "rb") as f:
        print(hashlib.sha256(f.read()).hexdigest(), os.path.basename(path), len(rows), "rows")

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", default="mcm-data")
    out = ap.parse_args().out
    cache = os.path.join(out, "raw")
    os.makedirs(cache, exist_ok=True)
    write(os.path.join(out, "ethusdt-1d.csv"), candles("ETHUSDT", cache))
    write(os.path.join(out, "btcusdt-1d.csv"), candles("BTCUSDT", cache))
    for base, args in (("ETH", ("0.01", "0.0001", 2, 4)), ("BTC", ("0.01", "0.00001", 2, 5))):
        with open(os.path.join(out, f"{base.lower()}-instrument.json"), "w", encoding="ascii") as f:
            json.dump(instrument(base, *args), f, indent=2)

if __name__ == "__main__":
    main()
