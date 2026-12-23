#!/usr/bin/env python3
"""Fetch BTCUSDT 1h klines from Binance public data API (no key needed)."""
import csv, json, sys, urllib.request

START = 1782864000000  # 2026-07-01T00:00:00Z
END = 1796083200000    # 2026-12-01T00:00:00Z (exclusive)
rows, start = [], START
while start < END:
    url = (f"https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT"
           f"&interval=1h&startTime={start}&endTime={END-1}&limit=1000")
    with urllib.request.urlopen(url, timeout=30) as r:
        batch = json.load(r)
    if not batch:
        break
    rows += batch
    start = batch[-1][0] + 3600_000
with open(sys.argv[1], "w", newline="") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    for k in rows:
        w.writerow([k[0], k[1], k[2], k[3], k[4], k[5]])
print(f"wrote {len(rows)} bars")
