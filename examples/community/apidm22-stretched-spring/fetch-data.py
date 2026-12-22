#!/usr/bin/env python3
"""Fetch confirmed OKX public BTC-USDT 1H candles for an exact window.

Usage: fetch_okx.py <output.csv> [end_ms] [bars]
Defaults reproduce the submitted backtest window. No API key required.
"""
import csv, json, sys, time, urllib.request

out = sys.argv[1] if len(sys.argv) > 1 else "btcusdt-1h.csv"
end_ms = int(sys.argv[2]) if len(sys.argv) > 2 else 1797944400000  # first bar after the window
want = int(sys.argv[3]) if len(sys.argv) > 3 else 17520

rows, after = {}, end_ms
while len(rows) < want:
    url = ("https://www.okx.com/api/v5/market/history-candles"
           f"?instId=BTC-USDT&bar=1H&limit=300&after={after}")
    req = urllib.request.Request(url, headers={"User-Agent": "bytex-community-backtest/1.0"})
    with urllib.request.urlopen(req, timeout=30) as r:
        data = json.load(r)["data"]
    if not data:
        break
    for d in data:
        if d[8] == "1":  # confirmed candles only
            rows[int(d[0])] = (d[1], d[2], d[3], d[4], d[5])
    after = min(int(d[0]) for d in data)
    print(f"{len(rows)} bars, oldest {after}", file=sys.stderr)
    time.sleep(0.25)

keep = sorted(rows)[-want:]
with open(out, "w", newline="") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    for ts in keep:
        w.writerow([ts, *rows[ts]])
print(f"wrote {len(keep)} bars {keep[0]}..{keep[-1]} -> {out}")
