#!/usr/bin/env python3
"""Fetch confirmed 1H BTC-USDT spot candles from OKX public REST API (no API key required).

Writes chronologically ascending CSV with bar-close UTC ISO timestamps
(`timestamp,open,high,low,close,volume`) compatible with `bytex catalog import-csv`.
"""

import hashlib
import json
import sys
import time
import urllib.parse
import urllib.request
from datetime import datetime, timezone

INST_ID = "BTC-USDT"
BAR = "1H"
BAR_MS = 3_600_000
START_MS = int(datetime(2025, 7, 1, 0, 0, 0, tzinfo=timezone.utc).timestamp() * 1000)
END_MS = int(datetime(2026, 7, 1, 0, 0, 0, tzinfo=timezone.utc).timestamp() * 1000)


def fetch_page(after_ms: int) -> list:
    params = urllib.parse.urlencode({
        "instId": INST_ID,
        "bar": BAR,
        "after": str(after_ms),
        "limit": "300",
    })
    url = f"https://www.okx.com/api/v5/market/history-candles?{params}"
    req = urllib.request.Request(url, headers={"User-Agent": "bytex-community-fetch/1.0"})
    with urllib.request.urlopen(req, timeout=20) as resp:
        payload = json.loads(resp.read().decode("utf-8"))
    if payload.get("code") != "0":
        raise RuntimeError(f"OKX API error: {payload}")
    return payload.get("data", [])


def main() -> int:
    out_path = sys.argv[1] if len(sys.argv) > 1 else "okx_btcusdt_1h_2026h1.csv"
    rows: dict[int, tuple[str, str, str, str, str]] = {}
    cursor = END_MS

    while cursor > START_MS:
        page = fetch_page(cursor)
        if not page:
            break
        oldest = None
        for entry in page:
            # OKX row: [ts_open_ms, o, h, l, c, vol_base, volCcy, volCcyQuote, confirm]
            open_ms = int(entry[0])
            confirm = entry[8]
            if oldest is None or open_ms < oldest:
                oldest = open_ms
            if confirm == "1" and START_MS <= open_ms < END_MS:
                rows[open_ms] = (entry[1], entry[2], entry[3], entry[4], entry[5])
        if oldest is None or oldest >= cursor:
            break
        cursor = oldest
        time.sleep(0.12)

    ordered = sorted(rows.items())
    with open(out_path, "w", encoding="utf-8", newline="\n") as f:
        f.write("timestamp,open,high,low,close,volume\n")
        for open_ms, (o, h, l, c, v) in ordered:
            # Bytex bar timestamp is the bar's close time (UTC ISO-8601).
            close_dt = datetime.fromtimestamp((open_ms + BAR_MS) / 1000, tz=timezone.utc)
            ts_iso = close_dt.strftime("%Y-%m-%dT%H:%M:%SZ")
            f.write(f"{ts_iso},{o},{h},{l},{c},{v}\n")

    h = hashlib.sha256(open(out_path, "rb").read()).hexdigest()
    print(f"Wrote {len(ordered)} confirmed 1H bars to {out_path} (sha256={h})")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
