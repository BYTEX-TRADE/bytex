#!/usr/bin/env python3
"""Download confirmed BTC-USDT 15m candles from OKX public REST (no API key).

Usage: fetch-data.py [output.csv] [pages]
Each page is 100 candles; the reported run used 70 pages (6,999 confirmed
bars, 2026-10-03T03:30:00Z .. 2026-12-15T01:00:00Z).
"""
import csv
import json
import sys
import time
import urllib.request

OUT = sys.argv[1] if len(sys.argv) > 1 else "btc-usdt-15m-okx.csv"
PAGES = int(sys.argv[2]) if len(sys.argv) > 2 else 70

rows = {}
after = None
for _ in range(PAGES):
    url = "https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=15m&limit=100"
    if after:
        url += f"&after={after}"
    req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
    with urllib.request.urlopen(req, timeout=20) as resp:
        data = json.load(resp).get("data", [])
    if not data:
        break
    for r in data:
        if r[8] == "1":  # confirmed candle only
            rows[int(r[0])] = r
    after = data[-1][0]
    time.sleep(0.15)

ordered = [rows[k] for k in sorted(rows)]
with open(OUT, "w", newline="") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    for r in ordered:
        w.writerow([r[0], r[1], r[2], r[3], r[4], r[5]])
print(f"wrote {len(ordered)} bars to {OUT}")
