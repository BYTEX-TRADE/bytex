"""Downloads the three daily price series this strategy reads and writes them as CSV files for `catalog import-csv`,
each with the instrument definition that `catalog add-instrument` reads.

usage: python get_data.py <output-dir>

Needs Python 3.9 or later and nothing else. Binance months come from its public archive and are checked against the
checksum published beside each file. Coinbase days come from its public market data endpoint. No account or key is used.
"""
import datetime as dt
import hashlib
import io
import json
import sys
import time
import urllib.request
import zipfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

FIRST, LAST = dt.date(2023, 3, 13), dt.date(2026, 11, 30)
ARCHIVE = "https://data.binance.vision/data/spot/monthly/klines/{0}/1d/{0}-1d-{1}.zip"
COINBASE = "https://api.exchange.coinbase.com/products/BTC-USD/candles?granularity=86400&start={}&end={}"


def instrument(symbol, base, quote, price_places, size_places):
    return {
        "kind": "CurrencyPair", "id": f"bx-market:v2/SIM/{symbol}", "rawSymbol": symbol,
        "assetClass": "crypto", "instrumentClass": "spot", "baseCurrency": base, "quoteCurrency": quote,
        "pricePrecision": price_places, "priceIncrement": f"{10 ** -price_places:.{price_places}f}",
        "sizePrecision": size_places, "sizeIncrement": f"{10 ** -size_places:.{size_places}f}",
        "makerFee": 0.001, "takerFee": 0.001, "eventTime": 0, "createdTime": 0,
    }


def get(url):
    for attempt in range(6):
        try:
            request = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
            with urllib.request.urlopen(request, timeout=30) as reply:
                return reply.read()
        except OSError:
            if attempt == 5:
                raise
            time.sleep(2 * (attempt + 1))


def binance_month(symbol, month):
    url = ARCHIVE.format(symbol, month)
    packed = get(url)
    if hashlib.sha256(packed).hexdigest() != get(url + ".CHECKSUM").decode().split()[0]:
        raise SystemExit(f"checksum mismatch: {url}")
    with zipfile.ZipFile(io.BytesIO(packed)) as archive:
        lines = archive.read(archive.namelist()[0]).decode().splitlines()
    rows = {}
    for line in lines:
        cells = line.split(",")
        if cells[0].isdigit():
            seconds = int(cells[0][:10])  # milliseconds until 2024, microseconds since
            rows[dt.datetime.fromtimestamp(seconds, dt.timezone.utc).date()] = cells[1:6]
    return rows


def binance(symbol):
    months = sorted({(FIRST + dt.timedelta(n)).strftime("%Y-%m") for n in range((LAST - FIRST).days + 1)})
    rows = {}
    with ThreadPoolExecutor(6) as pool:
        for part in pool.map(lambda month: binance_month(symbol, month), months):
            rows.update(part)
    return rows


def coinbase():
    rows, start = {}, FIRST
    while start <= LAST:
        end = min(start + dt.timedelta(249), LAST)
        for seconds, low, high, open_, close, volume in json.loads(get(COINBASE.format(start, end)), parse_float=str):
            rows[dt.datetime.fromtimestamp(seconds, dt.timezone.utc).date()] = [str(v) for v in (open_, high, low, close, volume)]
        start = end + dt.timedelta(1)
    return rows


def main():
    out = Path(sys.argv[1])
    out.mkdir(parents=True, exist_ok=True)
    days = [FIRST + dt.timedelta(n) for n in range((LAST - FIRST).days + 1)]
    for name, rows, terms in (
            ("btcusdt", binance("BTCUSDT"), ("BTC", "USDT", 2, 5)),
            ("usdcusdt", binance("USDCUSDT"), ("USDC", "USDT", 5, 0)),
            ("btcusd", coinbase(), ("BTC", "USD", 2, 5))):
        missing = [day for day in days if day not in rows]
        if missing:
            raise SystemExit(f"{name}: {len(missing)} days missing, first {missing[0]}")
        # A bar is stamped when it closes: the following midnight, UTC.
        text = "timestamp,open,high,low,close,volume\n" + "".join(
            f"{int(dt.datetime.combine(day + dt.timedelta(1), dt.time(), dt.timezone.utc).timestamp() * 1000)},{','.join(rows[day])}\n"
            for day in days)
        (out / f"{name}.csv").write_bytes(text.encode())
        (out / f"{name}.json").write_text(json.dumps(instrument(name.upper(), *terms), indent=2))
        print(f"{name}.csv  {len(days)} days  sha256 {hashlib.sha256(text.encode()).hexdigest()}")


if __name__ == "__main__":
    main()
