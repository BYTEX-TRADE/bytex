#!/usr/bin/env python3
"""Download the exact BTCUSDT 15m dataset used by the submitted backtest.

Source: Binance public market-data API (data-api.binance.vision, no key),
GET /api/v3/klines?symbol=BTCUSDT&interval=15m. Fixed window:
2026-07-02T10:45:00Z to 2026-12-29T10:15:00Z bar open times, 17,279 bars.
Writes ./btcusdt-15m.csv next to this script; expected SHA-256:
5649b9fe0577c762a818c6961895635f43470007e8652e73a8b3740f1bf014c0
"""
import hashlib
import json
import os
import urllib.request

START_MS = 1782989100000
END_MS = 1798539300000 + 900000  # exclusive: last bar open + 15m
BASE = "https://data-api.binance.vision/api/v3/klines"

rows, cur = [], START_MS
while cur < END_MS:
    url = (f"{BASE}?symbol=BTCUSDT&interval=15m&limit=1000"
           f"&startTime={cur}&endTime={END_MS}")
    with urllib.request.urlopen(url, timeout=30) as r:
        data = json.load(r)
    if not data:
        break
    rows += data
    cur = data[-1][0] + 1
    if len(data) < 1000:
        break

seen = {r[0]: r for r in rows}
rows = [seen[k] for k in sorted(seen) if START_MS <= k < END_MS]
out = os.path.join(os.path.dirname(os.path.abspath(__file__)), "btcusdt-15m.csv")
with open(out, "w") as f:
    f.write("open_time_ms,open,high,low,close,volume\n")
    for r in rows:
        f.write(f"{r[0]},{r[1]},{r[2]},{r[3]},{r[4]},{r[5]}\n")
print(len(rows), "bars ->", out)
print("sha256", hashlib.sha256(open(out, "rb").read()).hexdigest())
