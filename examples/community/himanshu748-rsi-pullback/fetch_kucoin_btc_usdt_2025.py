#!/usr/bin/env python3
"""Download the KuCoin BTC-USDT one-hour 2025 candles used by the reference run.

Writes timestamp,open,high,low,close,volume rows with Unix-millisecond timestamps.
Uses only Python's standard library and prints the CSV SHA-256 checksum.
"""

import csv
import hashlib
import json
import sys
import time
import urllib.request

START = 1735689600  # 2025-01-01T00:00:00Z
END = 1767225600  # 2026-01-01T00:00:00Z
URL = "https://api.kucoin.com/api/v1/market/candles?type=1hour&symbol=BTC-USDT&startAt={start}&endAt={end}"


def fetch_chunk(start: int, end: int) -> list[list[str]]:
    url = URL.format(start=start, end=end)
    for attempt in range(4):
        try:
            with urllib.request.urlopen(url, timeout=30) as response:
                payload = json.load(response)
            if payload.get("code") != "200000":
                raise RuntimeError(f"KuCoin returned an error payload: {payload}")
            return payload["data"]
        except Exception:
            if attempt == 3:
                raise
            time.sleep(2 * (attempt + 1))
    raise AssertionError("unreachable")


def main() -> int:
    output = sys.argv[1] if len(sys.argv) > 1 else "kucoin-btc-usdt-1h-2025.csv"
    rows = []
    cursor = START
    while cursor < END:
        chunk_end = min(END, cursor + 1500 * 3600)
        rows.extend(fetch_chunk(cursor, chunk_end))
        cursor = chunk_end
        time.sleep(0.4)

    by_timestamp = {int(row[0]): row for row in rows}
    ordered = [by_timestamp[key] for key in sorted(by_timestamp)]
    expected = (END - START) // 3600
    if len(ordered) != expected:
        raise RuntimeError(f"expected {expected} hourly rows, received {len(ordered)}")

    with open(output, "w", newline="") as handle:
        writer = csv.writer(handle)
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for row in ordered:
            # KuCoin returns time, open, close, high, low, volume, turnover.
            writer.writerow([int(row[0]) * 1000, row[1], row[3], row[4], row[2], row[5]])

    digest = hashlib.sha256(open(output, "rb").read()).hexdigest()
    print(f"wrote {len(ordered)} rows to {output}")
    print(f"sha256 {digest}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
