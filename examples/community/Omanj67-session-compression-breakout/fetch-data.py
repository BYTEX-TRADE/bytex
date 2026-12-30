#!/usr/bin/env python3
"""Fetch BTC-USD hourly candles from the public Coinbase Exchange API (no key needed).

Writes btc-usd-1h-coinbase.csv next to this script: timestamp (unix seconds, UTC),
open, high, low, close, volume. Default range is the exact range used for the
committed backtest result; the CSV checksum in README.md identifies that snapshot.
"""
import csv, datetime, hashlib, json, sys, time, urllib.request

START = datetime.datetime(2023, 1, 1, tzinfo=datetime.timezone.utc)
END = datetime.datetime(2026, 12, 29, tzinfo=datetime.timezone.utc)
if len(sys.argv) > 2:
    START = datetime.datetime.fromisoformat(sys.argv[1]).replace(tzinfo=datetime.timezone.utc)
    END = datetime.datetime.fromisoformat(sys.argv[2]).replace(tzinfo=datetime.timezone.utc)

rows = {}
t = int(START.timestamp()); end = int(END.timestamp())
while t < end:
    e = min(t + 300 * 3600, end)  # API returns at most 300 candles per request
    fmt = lambda ts: datetime.datetime.fromtimestamp(ts, datetime.timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ')
    url = (f"https://api.exchange.coinbase.com/products/BTC-USD/candles"
           f"?granularity=3600&start={fmt(t)}&end={fmt(e)}")
    req = urllib.request.Request(url, headers={"User-Agent": "bytex-community-strategy"})
    for attempt in range(4):
        try:
            with urllib.request.urlopen(req, timeout=30) as r:
                data = json.load(r)
            break
        except Exception as ex:
            print("retry", fmt(t), ex); time.sleep(3)
    for candle in data:  # [time, low, high, open, close, volume]
        rows[candle[0]] = candle
    t = e; time.sleep(0.12)

out = sorted(rows.values())
with open('btc-usd-1h-coinbase.csv', 'w', newline='') as f:
    w = csv.writer(f); w.writerow(['timestamp', 'open', 'high', 'low', 'close', 'volume'])
    for ts, low, high, op, cl, vol in out:
        w.writerow([ts, op, high, low, cl, vol])
print(len(out), "bars", out[0][0], "->", out[-1][0])
print("sha256", hashlib.sha256(open('btc-usd-1h-coinbase.csv', 'rb').read()).hexdigest())
