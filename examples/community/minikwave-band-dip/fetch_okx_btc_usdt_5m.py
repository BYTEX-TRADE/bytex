#!/usr/bin/env python3
"""Download closed OKX BTC-USDT 5-minute candles for a fixed UTC window to CSV.

Public market data only (no API key). Output columns:
    timestamp,open,high,low,close,volume

`timestamp` is the bar's close time in Unix milliseconds (OKX reports the open
time; 300000 ms is added so the bar is stamped at its close, as the Bytex
adapter re-stamps it). `volume` is the base-currency (BTC) amount, which is what
OKX field 5 carries for SPOT instruments.

Usage:
    python3 fetch_okx_btc_usdt_5m.py okx-btc-usdt-5m.csv
"""
import hashlib
import json
import sys
import time
import urllib.request
from datetime import datetime, timezone

INST_ID = "BTC-USDT"
BAR = "5m"
STEP_MS = 5 * 60 * 1000
START = int(datetime(2026, 9, 1, 0, 0, tzinfo=timezone.utc).timestamp() * 1000)
END = int(datetime(2026, 12, 31, 0, 0, tzinfo=timezone.utc).timestamp() * 1000)  # exclusive
URL = "https://www.okx.com/api/v5/market/history-candles?instId={inst}&bar={bar}&limit=300&after={after}"
HEADERS = {"User-Agent": "Mozilla/5.0 (compatible; bytex-community-strategy-data/1.0)"}


def get_page(after_ms):
    url = URL.format(inst=INST_ID, bar=BAR, after=after_ms)
    request = urllib.request.Request(url, headers=HEADERS)
    for attempt in range(5):
        try:
            with urllib.request.urlopen(request, timeout=30) as response:
                payload = json.loads(response.read().decode("utf-8"))
            if payload.get("code") != "0":
                raise RuntimeError(f"OKX error: {payload}")
            return payload["data"]
        except Exception as error:  # noqa: BLE001 - retry transient network/rate errors
            if attempt == 4:
                raise
            wait = 1.5 * (attempt + 1)
            print(f"retry {attempt + 1} after {error!r}; sleeping {wait:.1f}s", file=sys.stderr)
            time.sleep(wait)


def main():
    out_path = sys.argv[1] if len(sys.argv) > 1 else "okx-btc-usdt-5m.csv"
    rows = {}
    cursor = END + 1  # `after` returns candles strictly older than this timestamp
    while True:
        data = get_page(cursor)
        if not data:
            break
        oldest = None
        for row in data:
            ts = int(row[0])
            oldest = ts if oldest is None else min(oldest, ts)
            if START <= ts < END and row[8] == "1":  # closed candles only
                rows[ts] = row
        if oldest is not None and oldest <= START:
            break
        if oldest is None or oldest >= cursor:
            break
        cursor = oldest
        time.sleep(0.15)  # history-candles allows 20 requests / 2 s

    ordered = [rows[ts] for ts in sorted(rows)]
    with open(out_path, "w", encoding="utf-8", newline="") as handle:
        handle.write("timestamp,open,high,low,close,volume\n")
        for row in ordered:
            ts = int(row[0]) + STEP_MS  # open time -> close time
            handle.write(f"{ts},{row[1]},{row[2]},{row[3]},{row[4]},{row[5]}\n")

    digest = hashlib.sha256(open(out_path, "rb").read()).hexdigest()
    first = datetime.fromtimestamp(int(ordered[0][0]) / 1000, tz=timezone.utc)
    last = datetime.fromtimestamp(int(ordered[-1][0]) / 1000, tz=timezone.utc)
    print(f"wrote {len(ordered)} bars to {out_path}")
    print(f"open-time range: {first.isoformat()} -> {last.isoformat()}")
    print(f"sha256: {digest}")


if __name__ == "__main__":
    main()
