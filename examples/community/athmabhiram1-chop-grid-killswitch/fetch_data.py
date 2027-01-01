#!/usr/bin/env python3
"""Download real Binance public BTCUSDT 15m spot klines and write the CSV the
Bytex catalog importer expects, plus print its SHA-256.

Endpoint: https://data-api.binance.vision/api/v3/klines (public market data,
no key, no account).

`timestamp` written to the CSV is the kline CLOSE time in unix milliseconds
(open time + 15m), NOT the Binance open time: the engine's Binance adapter
stamps bars at close (BinanceHistory: closeTime element + 1ms == open + 15m,
and TimeBarAggregator defaults to timestamp-on-close), so the CSV must match
that convention for the catalog bars to be the bars a live adapter returns.

    timestamp,open,high,low,close,volume

Window (by kline OPEN time, as Binance pages): by default
2023-01-01T00:00:00Z <= open_time < 2026-01-01T00:00:00Z, so the first close
stamp is 2023-01-01T00:15:00Z and the last is 2026-01-01T00:00:00Z.

Usage:
    python fetch_data.py [output.csv] [--start-ms N] [--end-ms N]
"""
import argparse, hashlib, json, sys, urllib.parse, urllib.request

BASE = "https://data-api.binance.vision/api/v3/klines"
BAR_MS = 900_000


def fetch_page(start_ms: int, end_ms: int):
    qs = urllib.parse.urlencode({
        "symbol": "BTCUSDT", "interval": "15m",
        "startTime": start_ms, "endTime": end_ms - 1, "limit": 1000,
    })
    req = urllib.request.Request(f"{BASE}?{qs}", headers={"User-Agent": "bytex-hackathon-fetch/1.0"})
    with urllib.request.urlopen(req, timeout=60) as r:
        return json.load(r)


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("output", nargs="?", default="btcusdt-15m.csv")
    ap.add_argument("--start-ms", type=int, default=1672531200000,
                    help="first kline OPEN time, unix ms (default 2023-01-01T00:00:00Z)")
    ap.add_argument("--end-ms", type=int, default=1767225600000,
                    help="exclusive end by kline OPEN time, unix ms (default 2026-01-01T00:00:00Z)")
    a = ap.parse_args()

    rows, start = [], a.start_ms
    while start < a.end_ms:
        page = fetch_page(start, a.end_ms)
        if not page:
            break
        rows.extend(page)
        start = page[-1][0] + BAR_MS  # next bar after last open time
        print(f"fetched {len(rows)} bars, last open {page[-1][0]}", file=sys.stderr)
    rows = [r for r in rows if a.start_ms <= r[0] < a.end_ms]
    with open(a.output, "w", newline="") as f:
        f.write("timestamp,open,high,low,close,volume\n")
        for r in rows:  # [openTime, open, high, low, close, volume, closeTime, ...]
            # Uniform grid stamp open+15m (== closeTime+1 for every regular bar).
            # One irregular bar exists in 2023-2025: the 2023-03-24 12:30 bar, whose
            # Binance closeTime is 12:39:41.646 (exchange halt, then no bars until
            # 14:00). It is still stamped at the regular 12:45 close to keep the
            # 15m grid aligned; bar-indexed indicators see the same bar sequence.
            if r[6] + 1 != r[0] + BAR_MS:
                print(f"irregular closeTime: open={r[0]} closeTime+1={r[6] + 1} grid_close={r[0] + BAR_MS}", file=sys.stderr)
            f.write(f"{r[0] + BAR_MS},{r[1]},{r[2]},{r[3]},{r[4]},{r[5]}\n")
    digest = hashlib.sha256(open(a.output, "rb").read()).hexdigest()
    print(f"wrote {a.output}: {len(rows)} bars, first_close={rows[0][0] + BAR_MS} last_close={rows[-1][0] + BAR_MS}")
    print(f"sha256 {digest}  {a.output}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
