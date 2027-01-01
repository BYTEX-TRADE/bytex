#!/usr/bin/env python3
"""Download real Binance public BTCUSDT 15m spot klines and write the CSV the
Bytex catalog importer expects, plus print its SHA-256.

Endpoint: https://data-api.binance.vision/api/v3/klines (public market data,
no key, no account). `timestamp` is the kline OPEN time in unix milliseconds
(Binance convention); the importer is run with --timestamp-format unix_ms:
    timestamp,open,high,low,close,volume
Window: 2023-01-01T00:00:00Z <= open_time < 2026-01-01T00:00:00Z (3 years,
35,040 bars/year at 15m -> 105,120 bars including leap year 2024).
Usage:  python fetch_data.py [output.csv]
"""
import hashlib, json, sys, urllib.parse, urllib.request

BASE = "https://data-api.binance.vision/api/v3/klines"
START_MS = 1672531200000  # 2023-01-01T00:00:00Z
END_MS = 1767225600000    # 2026-01-01T00:00:00Z (exclusive)


def fetch_page(start_ms: int):
    qs = urllib.parse.urlencode({
        "symbol": "BTCUSDT", "interval": "15m",
        "startTime": start_ms, "endTime": END_MS - 1, "limit": 1000,
    })
    req = urllib.request.Request(f"{BASE}?{qs}", headers={"User-Agent": "bytex-hackathon-fetch/1.0"})
    with urllib.request.urlopen(req, timeout=60) as r:
        return json.load(r)


def main() -> int:
    out = sys.argv[1] if len(sys.argv) > 1 else "btcusdt-15m.csv"
    rows, start = [], START_MS
    while start < END_MS:
        page = fetch_page(start)
        if not page:
            break
        rows.extend(page)
        start = page[-1][0] + 900_000  # next bar after last open time
        print(f"fetched {len(rows)} bars, last open {page[-1][0]}", file=sys.stderr)
    rows = [r for r in rows if START_MS <= r[0] < END_MS]
    with open(out, "w", newline="") as f:
        f.write("timestamp,open,high,low,close,volume\n")
        for r in rows:  # [openTime, open, high, low, close, volume, closeTime, ...]
            f.write(f"{r[0]},{r[1]},{r[2]},{r[3]},{r[4]},{r[5]}\n")
    digest = hashlib.sha256(open(out, "rb").read()).hexdigest()
    print(f"wrote {out}: {len(rows)} bars, first={rows[0][0]} last={rows[-1][0]}")
    print(f"sha256 {digest}  {out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
