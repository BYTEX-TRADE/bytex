#!/usr/bin/env python3
"""Fetch OKX BTC-USDT spot 4h candles (public API, no key) as catalog CSV.

Writes btcusdt-4h.csv with columns timestamp,open,high,low,close,volume
(timestamp = bar open time, unix milliseconds, UTC). Only confirmed
(closed) bars are kept. The exact file used for the submitted result is
identified by SHA-256 in README.md; re-running later returns more bars.
"""
import csv
import json
import time
import urllib.request

START_MS = 1609459200000  # 2021-01-01T00:00:00Z
END_MS = 1797523200000    # 2026-12-17T16:00:00Z, last bar of the submitted run


def main() -> None:
    rows = {}
    after = None
    while True:
        url = "https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=4H&limit=300"
        if after:
            url += f"&after={after}"
        request = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
        with urllib.request.urlopen(request, timeout=60) as response:
            data = json.load(response).get("data", [])
        if not data:
            break
        for row in data:
            if row[8] == "1":  # confirmed bar only
                rows[int(row[0])] = row[:6]
        oldest = min(int(row[0]) for row in data)
        if oldest <= START_MS:
            break
        after = oldest
        time.sleep(0.3)  # stay well under the public rate limit

    out = [rows[k] for k in sorted(rows) if START_MS <= k <= END_MS]
    with open("btcusdt-4h.csv", "w", newline="") as handle:
        writer = csv.writer(handle)
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        writer.writerows(out)
    print(f"wrote {len(out)} bars, {out[0][0]} .. {out[-1][0]}")


if __name__ == "__main__":
    main()
