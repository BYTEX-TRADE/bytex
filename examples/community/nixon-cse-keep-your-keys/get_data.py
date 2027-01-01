#!/usr/bin/env python3
"""Fetch Binance's public 5-minute candles and prepare them for Bytex.

The strategy acts on the hour, so only the candle that ends on each hour is kept.
Every monthly file is checked against the checksum Binance publishes beside it.

  python3 get_data.py BTCUSDT 2022-07 2026-11 ./data           the full run
  python3 get_data.py BTCUSDT 2022-11 2022-11 ./data-quick     the quick run
"""
import csv, hashlib, io, json, pathlib, sys, urllib.request, zipfile

URL = "https://data.binance.vision/data/spot/monthly/klines/{0}/5m/{0}-5m-{1}.zip"
EXCHANGES = ("EXCHANGE1", "EXCHANGE2", "EXCHANGE3")
FIVE_MINUTES, HOUR = 300_000, 3_600_000
MARKET = {
    "kind": "CurrencyPair", "assetClass": "crypto", "instrumentClass": "spot", "quoteCurrency": "USDT",
    "pricePrecision": 2, "priceIncrement": "0.01", "makerFee": 0.001, "takerFee": 0.001,
}
SIZES = {"BTCUSDT": (5, "0.00001"), "ETHUSDT": (4, "0.0001")}


def months(first, last):
    year, month = map(int, first.split("-"))
    while f"{year}-{month:02d}" <= last:
        yield f"{year}-{month:02d}"
        year, month = (year + 1, 1) if month == 12 else (year, month + 1)


def read(url):
    with urllib.request.urlopen(url, timeout=60) as reply:
        return reply.read()


def fetch(symbol, month, cache):
    url = URL.format(symbol, month)
    path = cache / url.rsplit("/", 1)[1]
    if not path.exists():
        path.write_bytes(read(url))
    expected = read(url + ".CHECKSUM").decode().split()[0]
    if hashlib.sha256(path.read_bytes()).hexdigest() != expected:
        path.unlink()
        raise SystemExit(f"{path.name}: the file does not match Binance's checksum. Run this again.")
    return path


def candles(path):
    """Yield (end time in ms, open, high, low, close, volume) for each candle that ends on the hour."""
    with zipfile.ZipFile(path) as archive, archive.open(archive.namelist()[0]) as raw:
        for row in csv.reader(io.TextIOWrapper(raw, "utf-8")):
            if not row or not row[0].isdigit():
                continue
            start = int(row[0])
            if start > 10**14:  # Binance writes microseconds from 2025 on
                start //= 1000
            if (start + FIVE_MINUTES) % HOUR == 0:
                yield (start + FIVE_MINUTES, *row[1:6])


def prepare(symbol, files, out):
    out.mkdir(parents=True, exist_ok=True)
    rows = sorted({row[0]: row for path in files for row in candles(path)}.values())
    target = out / "candles.csv"
    with target.open("w", newline="") as f:
        writer = csv.writer(f, lineterminator="\n")
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        writer.writerows(rows)
    for exchange in EXCHANGES:
        market = MARKET | {
            "id": f"bx-market:v2/{exchange}/{symbol}", "rawSymbol": symbol, "baseCurrency": symbol[:3],
            "sizePrecision": SIZES[symbol][0], "sizeIncrement": SIZES[symbol][1],
        }
        (out / f"{exchange}.json").write_text(json.dumps(market, indent=2) + "\n")
    print(f"{len(rows)} candles written to {target}")
    print("sha256", hashlib.sha256(target.read_bytes()).hexdigest())
    return rows


if __name__ == "__main__":
    if len(sys.argv) != 5:
        raise SystemExit(__doc__)
    symbol, first, last, folder = *sys.argv[1:4], pathlib.Path(sys.argv[4])
    cache = folder / "binance"
    cache.mkdir(parents=True, exist_ok=True)
    prepare(symbol, [fetch(symbol, month, cache) for month in months(first, last)], folder)
