#!/usr/bin/env python3
"""Fetch real BTCUSDT 1h klines from Binance public market-data API.

Source: https://data-api.binance.vision/api/v3/klines (public, no key).
Window: 2024-01-01T00:00:00Z .. 2026-12-28T00:00:00Z (exclusive end),
i.e. last bar opens 2026-12-27T23:00:00Z. Writes btcusdt-1h.csv with
columns timestamp,open,high,low,close,volume (timestamp = unix ms, bar open).
"""
import csv, json, sys, time, urllib.request

BASE = "https://data-api.binance.vision/api/v3/klines"
START_MS = 1704067200000   # 2024-01-01T00:00:00Z
END_MS = 1798416000000     # 2026-12-28T00:00:00Z (exclusive)
OUT = "btcusdt-1h.csv"

rows = []
start = START_MS
while start < END_MS:
    url = f"{BASE}?symbol=BTCUSDT&interval=1h&startTime={start}&endTime={END_MS - 1}&limit=1000"
    req = urllib.request.Request(url, headers={"User-Agent": "bytex-realdata-fetch/1.0"})
    with urllib.request.urlopen(req, timeout=30) as r:
        batch = json.load(r)
    if not batch:
        break
    for k in batch:
        # k: [openTime, open, high, low, close, volume, closeTime, ...]
        if int(k[0]) < END_MS:
            rows.append([int(k[0]), k[1], k[2], k[3], k[4], k[5]])
    start = int(batch[-1][0]) + 3600_000
    print(f"fetched up to {batch[-1][0]}, total {len(rows)}", file=sys.stderr)
    time.sleep(0.2)

rows.sort(key=lambda r: r[0])
# sanity: hourly, contiguous, no duplicates
assert len({r[0] for r in rows}) == len(rows), "duplicate timestamps"
gaps = [(a[0], b[0]) for a, b in zip(rows, rows[1:]) if b[0] - a[0] != 3600_000]
print(f"bars={len(rows)} first={rows[0][0]} last={rows[-1][0]} gaps={gaps}", file=sys.stderr)

with open(OUT, "w", newline="") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    w.writerows(rows)
print(f"wrote {OUT}: {len(rows)} bars")
