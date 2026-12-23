#!/usr/bin/env python3
"""Download the exact public BTCUSDT hourly bars used by this entry.

Source: Binance public market-data mirror (data-api.binance.vision), no key.
Window: 2024-01-01T00:00:00Z through 2026-12-21T23:00:00Z, hourly open times.
Output CSV columns: timestamp (unix_ms),open,high,low,close,volume.
"""

import csv
import datetime
import json
import sys
import time
import urllib.request

START = int(datetime.datetime(2024, 1, 1, tzinfo=datetime.timezone.utc).timestamp() * 1000)
END = int(datetime.datetime(2026, 12, 22, tzinfo=datetime.timezone.utc).timestamp() * 1000)
OUT = sys.argv[1] if len(sys.argv) > 1 else "btcusdt-1h.csv"


def main() -> None:
    rows = []
    cursor = START
    while cursor < END:
        url = (
            "https://data-api.binance.vision/api/v3/klines"
            f"?symbol=BTCUSDT&interval=1h&startTime={cursor}&endTime={END - 1}&limit=1000"
        )
        with urllib.request.urlopen(url, timeout=30) as response:
            data = json.load(response)
        if not data:
            break
        rows.extend(data)
        cursor = data[-1][0] + 3_600_000
        time.sleep(0.2)

    with open(OUT, "w", newline="") as handle:
        writer = csv.writer(handle)
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for row in rows:
            writer.writerow([row[0], row[1], row[2], row[3], row[4], row[5]])
    print(f"wrote {len(rows)} bars to {OUT}")


if __name__ == "__main__":
    main()
