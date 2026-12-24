#!/usr/bin/env python3
"""Reads closed BTCUSDT spot candles from Binance's public market-data API (no key) and writes two CSV files.

  python fetch_data.py <output-directory>             the backtest window, 2022-02-04 to 2026-11-30
  python fetch_data.py <output-directory> --history   the years the rule was chosen on, 2017-09-01 to 2022-02-03

Writes BTCUSDT-1h.csv (signals) and BTCUSDT-5m.csv (execution), then prints the SHA-256 of each.
Binance labels a candle with its OPEN time. The Engine delivers a candle at the timestamp it is given, so this
script writes the CLOSE time. Importing open times would hand the strategy each hourly close an hour early.
In the backtest window the first 480 hourly candles only warm up the average: the first evening that can trade is 2022-02-04.
Standard library only.
"""
import concurrent.futures
import datetime
import hashlib
import http.client
import json
import pathlib
import sys
import time
import urllib.request

API = "https://data-api.binance.vision/api/v3/klines"
UTC = datetime.timezone.utc
WINDOW = (datetime.datetime(2022, 1, 15, 21, tzinfo=UTC), datetime.datetime(2026, 12, 1, tzinfo=UTC))
HISTORY = (datetime.datetime(2017, 9, 1, tzinfo=UTC), datetime.datetime(2022, 2, 4, tzinfo=UTC))
STEP = {"1h": 3_600_000, "5m": 300_000}


def page(interval, start, end):
    url = f"{API}?symbol=BTCUSDT&interval={interval}&startTime={start}&endTime={end}&limit=1000"
    for attempt in range(6):
        try:
            with urllib.request.urlopen(url, timeout=30) as response:
                return json.load(response)
        except (OSError, http.client.HTTPException, ValueError):  # also a reply that was cut short
            if attempt == 5:
                raise
            time.sleep(2 ** attempt)


def main():
    out = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else "community-data")
    out.mkdir(parents=True, exist_ok=True)
    history = "--history" in sys.argv
    start, end = (int(t.timestamp() * 1000) for t in (HISTORY if history else WINDOW))
    for interval, step in STEP.items():
        starts = range(start, end, 1000 * step)
        with concurrent.futures.ThreadPoolExecutor(6) as pool:
            pages = pool.map(lambda s: page(interval, s, min(s + 1000 * step, end) - 1), starts)
            rows = [row for p in pages for row in p]
        times = [row[0] for row in rows]
        if times != sorted(set(times)):
            sys.exit(f"{interval}: candles out of order or repeated")
        text = "timestamp,open,high,low,close,volume\n" + "".join(
            ",".join([str(row[0] + step), *row[1:6]]) + "\n" for row in rows)
        path = out / f"BTCUSDT-{interval}{'-history' if history else ''}.csv"
        path.write_bytes(text.encode())
        missing = (end - start) // step - len(rows)
        print(f"{path}: {len(rows)} candles, {missing} missing, sha256 {hashlib.sha256(text.encode()).hexdigest()}")


if __name__ == "__main__":
    main()
