#!/usr/bin/env python3
"""Rebuild the bar file this entry was measured on.

Source: OKX public REST, `/api/v5/market/history-candles`, no key, no account.
Instrument: BTC-USDT spot. Bar: 4H (OKX's own 4-hour candles, confirmed only).
Window: 2023-01-01T00:00:00Z up to the moment the script runs.

    python3 fetch.py okx-btcusdt-4h.csv

The file the published result.json was produced from has SHA-256
d72ba865a00c5be545a9f873000ad408d00a5001ed182d7a402adbd66e00494b
and 8,677 bars. Re-running this later appends newer bars, so the checksum only
matches for the same end date: pass --until to pin it.

    python3 fetch.py okx-btcusdt-4h.csv --until 1797465600000   # 2026-12-17T00:00:00Z
"""
import csv
import json
import sys
import time
import urllib.request

INST = "BTC-USDT"
BAR = "4H"
START_MS = 1672531200000  # 2023-01-01T00:00:00Z


def get(url):
    with urllib.request.urlopen(url, timeout=30) as r:
        return json.loads(r.read())


def main():
    out = sys.argv[1] if len(sys.argv) > 1 else "okx-btcusdt-4h.csv"
    until = None
    if "--until" in sys.argv:
        until = int(sys.argv[sys.argv.index("--until") + 1])

    rows = {}
    after = str(until) if until else ""
    while True:
        url = f"https://www.okx.com/api/v5/market/history-candles?instId={INST}&bar={BAR}&limit=100"
        if after:
            url += f"&after={after}"
        body = get(url)
        data = body.get("data") or []
        if not data:
            break
        oldest = min(int(r[0]) for r in data)
        for r in data:
            ts = int(r[0])
            # r[8] == "1" is OKX's "this candle is closed". A live candle would make the file differ per run.
            if START_MS <= ts <= (until or 10**15) and r[8] == "1":
                rows[ts] = r
        print(f"{len(data)} rows, oldest {oldest}, kept {len(rows)}", file=sys.stderr)
        if oldest <= START_MS:
            break
        after = str(oldest)
        time.sleep(0.25)

    with open(out, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for ts in sorted(rows):
            r = rows[ts]
            w.writerow([ts, r[1], r[2], r[3], r[4], r[5]])
    print(f"{len(rows)} bars -> {out}", file=sys.stderr)


if __name__ == "__main__":
    main()
