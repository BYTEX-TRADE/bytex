#!/usr/bin/env python3
"""Download confirmed OKX spot BTC-USDT 1-hour candles into a CSV for the Bytex catalog.

Source : OKX public REST  GET https://www.okx.com/api/v5/market/history-candles
Params : instId=BTC-USDT, bar=1H, limit=100, paginated with `after` (records older than ts)
Window : 2024-01-01 00:00:00 UTC up to the newest confirmed bar
Output : btc-usdt-1h-2024-01-01.csv  columns: timestamp,open,high,low,close,volume
         timestamp = bar open time in Unix milliseconds (UTC), volume = base (BTC) volume

Usage  : python3 fetch_okx_btcusdt_1h.py [output.csv]
"""
import hashlib
import json
import sys
import time
import urllib.request

START_MS = 1704067200000  # 2024-01-01T00:00:00Z
URL = "https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=1H&limit=100"


def get(after_ms):
    req = urllib.request.Request(URL + f"&after={after_ms}", headers={"User-Agent": "bytex-community-strategy-fetch/1.0"})
    with urllib.request.urlopen(req, timeout=30) as r:
        body = json.load(r)
    if body.get("code") != "0":
        raise RuntimeError(body)
    return body["data"]


def main():
    out = sys.argv[1] if len(sys.argv) > 1 else "btc-usdt-1h-2024-01-01.csv"
    rows = {}
    after = int(time.time() * 1000) + 3_600_000
    while True:
        data = get(after)
        if not data:
            break
        for ts, o, h, l, c, vol, *_rest, confirm in data:
            ts_i = int(ts)
            if ts_i < START_MS:
                continue
            if confirm != "1":  # skip the still-forming bar
                continue
            rows[ts_i] = (o, h, l, c, vol)
        oldest = int(data[-1][0])
        if oldest <= START_MS:
            break
        after = oldest
        time.sleep(0.12)
    ordered = sorted(rows)
    with open(out, "w", encoding="ascii", newline="\n") as f:
        f.write("timestamp,open,high,low,close,volume\n")
        for ts in ordered:
            o, h, l, c, v = rows[ts]
            f.write(f"{ts},{o},{h},{l},{c},{v}\n")
    digest = hashlib.sha256(open(out, "rb").read()).hexdigest()
    print(f"wrote {out}: {len(ordered)} bars")
    print(f"first {ordered[0]}  last {ordered[-1]}")
    print(f"sha256 {digest}")


if __name__ == "__main__":
    main()
