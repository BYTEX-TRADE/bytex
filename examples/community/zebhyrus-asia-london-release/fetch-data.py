#!/usr/bin/env python3
"""Fetch the exact backtest window: OKX public BTC-USDT 1H candles,
2026-07-01T00:00Z to 2026-12-26T00:00Z (confirmed bars only).

Writes btcusdt-1h-okx.csv next to this script and prints its SHA-256.
The window is closed, so rerunning produces the same file.
Expected: 4272 bars, sha256
15e11ad8dd0b22e13fd4ae8181c9f37e8c80379a01e56b89f651dfd194931744
"""
import calendar
import csv
import hashlib
import json
import os
import time
import urllib.request

START = calendar.timegm(time.strptime("2026-07-01", "%Y-%m-%d")) * 1000
END = calendar.timegm(time.strptime("2026-12-26", "%Y-%m-%d")) * 1000


def main() -> None:
    rows = {}
    after = END
    while True:
        url = (
            "https://www.okx.com/api/v5/market/history-candles"
            f"?instId=BTC-USDT&bar=1H&limit=300&after={after}"
        )
        request = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
        with urllib.request.urlopen(request, timeout=30) as response:
            data = json.load(response).get("data", [])
        if not data:
            break
        for row in data:
            ts = int(row[0])
            if START <= ts < END and row[8] == "1":  # confirmed bars only
                rows[ts] = row
        oldest = min(int(row[0]) for row in data)
        if oldest <= START:
            break
        after = oldest
        time.sleep(0.3)

    out = os.path.join(os.path.dirname(os.path.abspath(__file__)), "btcusdt-1h-okx.csv")
    with open(out, "w", newline="") as handle:
        writer = csv.writer(handle)
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for ts in sorted(rows):
            row = rows[ts]
            # OKX stamps the bar open; Bytex time candles are close-stamped,
            # so write the exclusive close (open + 1 hour).
            writer.writerow([ts + 3_600_000, row[1], row[2], row[3], row[4], row[5]])
    digest = hashlib.sha256(open(out, "rb").read()).hexdigest()
    print(f"bars {len(rows)} sha256 {digest}")


if __name__ == "__main__":
    main()
