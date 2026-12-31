#!/usr/bin/env python3
"""Download Binance BTCUSDT spot 1h klines and write a CSV the Bytex catalog importer reads.

Binance stamps each kline with its open time. Bytex bars carry the time the bar
closed, so the timestamp written here is open time plus one hour, in milliseconds.
Only closed hours are kept. Standard library only.
"""
import csv
import datetime as dt
import json
import sys
import time
import urllib.request

START = dt.datetime(2024, 1, 1, tzinfo=dt.timezone.utc)
END = dt.datetime(2026, 12, 29, tzinfo=dt.timezone.utc)  # exclusive, close time of the last bar
HOUR_MS = 3_600_000
URL = "https://api.binance.com/api/v3/klines?symbol=BTCUSDT&interval=1h&startTime={start}&endTime={end}&limit=1000"


def main() -> int:
    out = sys.argv[1] if len(sys.argv) > 1 else "btcusdt-1h.csv"
    start_ms = int(START.timestamp() * 1000)
    end_ms = int(END.timestamp() * 1000)
    rows = []
    while start_ms < end_ms:
        url = URL.format(start=start_ms, end=end_ms - 1)
        with urllib.request.urlopen(url, timeout=30) as resp:
            page = json.load(resp)
        if not page:
            break
        rows.extend(page)
        start_ms = page[-1][0] + HOUR_MS
        time.sleep(0.2)

    rows = [r for r in rows if r[0] + HOUR_MS <= end_ms]
    stamps = [r[0] for r in rows]
    gaps = sum(1 for a, b in zip(stamps, stamps[1:]) if b - a != HOUR_MS)
    with open(out, "w", newline="") as f:
        w = csv.writer(f, lineterminator="\n")
        w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for r in rows:
            w.writerow([r[0] + HOUR_MS, r[1], r[2], r[3], r[4], r[5]])
    print(f"wrote {len(rows)} bars to {out}, gaps: {gaps}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
