#!/usr/bin/env python3
"""Fetch the public BTCUSDT daily bars this backtest uses.

Source: Binance public market data (data-api.binance.vision), no account and
no API key. Fixed window: 2022-01-01 through 2025-12-31 UTC, complete
calendar years chosen before the run. Writes the CSV shape the Bytex catalog
imports and prints the row count and SHA-256 so a reviewer can tell whether
they fetched the same file.
"""

import csv
import hashlib
import json
import sys
import urllib.request

START_MS = 1640995200000  # 2022-01-01T00:00:00Z
END_MS = 1767225600000    # 2026-01-01T00:00:00Z, exclusive
URL = (
    "https://data-api.binance.vision/api/v3/klines"
    "?symbol=BTCUSDT&interval=1d&limit=1000&startTime={start}&endTime={end}"
)


def main() -> int:
    out = sys.argv[1] if len(sys.argv) > 1 else "btcusdt-1d-2022-2025.csv"
    rows = []
    start = START_MS
    while start < END_MS:
        request = urllib.request.Request(
            URL.format(start=start, end=END_MS - 1),
            headers={"User-Agent": "bytex-community-backtest/1.0"},
        )
        with urllib.request.urlopen(request, timeout=30) as response:
            page = json.load(response)
        if not page:
            break
        rows.extend(page)
        start = page[-1][0] + 86_400_000

    rows = [r for r in rows if START_MS <= r[0] < END_MS]
    rows.sort(key=lambda r: r[0])
    if len({r[0] for r in rows}) != len(rows):
        raise SystemExit("duplicate timestamps in fetched data")

    with open(out, "w", newline="") as handle:
        writer = csv.writer(handle)
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for r in rows:
            writer.writerow([r[0], r[1], r[2], r[3], r[4], r[5]])

    digest = hashlib.sha256(open(out, "rb").read()).hexdigest()
    print(f"{len(rows)} bars -> {out}")
    print(f"first {rows[0][0]} last {rows[-1][0]}")
    print(f"sha256 {digest}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
