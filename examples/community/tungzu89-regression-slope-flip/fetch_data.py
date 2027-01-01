#!/usr/bin/env python3
"""Download the exact public KuCoin candles used by this backtest (no API key).

Endpoint: GET https://api.kucoin.com/api/v1/market/candles
Rows come back as [time_s, open, close, high, low, volume, turnover];
this script writes timestamp(unix_ms),open,high,low,close,volume ascending.
Usage: python3 fetch_data.py [output.csv]
"""
import csv, hashlib, json, sys, time, urllib.request
from datetime import datetime, timezone

SYMBOL, KTYPE, BAR_S = "ETH-USDT", "1hour", 3600
START, END = 1781654400, 1797206400  # unix seconds, end exclusive
OUT = sys.argv[1] if len(sys.argv) > 1 else "kucoin-eth-usdt-1h.csv"

rows = {}
t = START
while t < END:
    chunk_end = min(t + 1400 * BAR_S, END)
    url = (f"https://api.kucoin.com/api/v1/market/candles?type={KTYPE}"
           f"&symbol={SYMBOL}&startAt={t}&endAt={chunk_end}")
    for attempt in range(6):
        req = urllib.request.Request(url, headers={"User-Agent": "bytex-community-backtest/1.0"})
        with urllib.request.urlopen(req, timeout=30) as resp:
            payload = json.loads(resp.read().decode())
        if payload.get("code") == "200000":
            break
        print("retry", attempt + 1, payload.get("code"), payload.get("msg"))
        time.sleep(2 + attempt * 3)
    else:
        raise SystemExit(f"KuCoin error: {payload}")
    for r in payload["data"]:
        ts = int(r[0])
        if START <= ts < END:
            rows[ts] = (ts * 1000, r[1], r[3], r[4], r[2], r[5])
    t = chunk_end
    time.sleep(0.35)

ordered = [rows[k] for k in sorted(rows)]
with open(OUT, "w", newline="") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    w.writerows(ordered)
print(f"{len(ordered)} bars -> {OUT}")
print("sha256", hashlib.sha256(open(OUT, "rb").read()).hexdigest())
