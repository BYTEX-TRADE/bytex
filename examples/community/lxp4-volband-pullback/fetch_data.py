#!/usr/bin/env python3
"""Fetch the public hourly OKX spot candles used by lxp4-volband-pullback and verify their checksums.

No API key, no account and no subscription are needed: this reads OKX's public market-data endpoint
(GET /api/v5/market/history-candles). Only the Python standard library is used.

What it writes
--------------
Two canonical CSV files under --out (default ./data):

    BTCUSDT-1h.csv, ETHUSDT-1h.csv
    columns: timestamp,open,high,low,close,volume
    timestamp: candle CLOSE time in Unix milliseconds
    volume:    base-currency volume (OKX spot "vol" field), as strings exactly as the venue returned them

Two normalisations are applied, both deterministic:

1. OKX stamps a candle with its OPEN time. The BYTEX engine stamps a time bar with its CLOSE time
   ("a timestamped bar covers the interval ending at its stamp"), and the engine's own OKX history
   adapter adds one interval to the venue's open time. This script therefore writes
   timestamp = open_time_ms + 3,600,000.
2. Only candles the venue flags as confirmed (field 8 == "1") are kept, with open time in
   [START, END). The script fails if any hourly candle in the window is missing, so a partial
   download can never pass the checksum.

Window: 2025-12-01 00:00:00 UTC (open time) to 2026-12-01 00:00:00 UTC (open time) -> 8,760 hourly
candles per instrument.

If the file written matches the SHA-256 recorded in checksums.txt the script exits 0; otherwise it
exits 1 and names the mismatch.
"""

from __future__ import annotations

import argparse
import csv
import datetime as dt
import hashlib
import json
import os
import sys
import time
import urllib.parse
import urllib.request

ENDPOINT = "https://www.okx.com/api/v5/market/history-candles"
USER_AGENT = "lxp4-volband-pullback/1.0 (public market data; python urllib)"
START = dt.datetime(2025, 12, 1, 0, 0, 0, tzinfo=dt.timezone.utc)
END = dt.datetime(2026, 12, 1, 0, 0, 0, tzinfo=dt.timezone.utc)
STEP_MS = 3_600_000
PAGE = 100  # OKX /api/v5/market/history-candles maximum page size
SLEEP_S = 0.12  # stay far below OKX's public rate limit (20 requests / 2 s per IP)

INSTRUMENTS = {
    "BTCUSDT": {"okx_inst_id": "BTC-USDT", "sha256": "cb1443ac7a2d5ee196e9c95c0958857edae392e17b271c41a200ac907ff359ce"},
    "ETHUSDT": {"okx_inst_id": "ETH-USDT", "sha256": "4f23fa9b271067867bc82f5ebb868ea9511b2cce4ab53b65d2d84b08b39d6937"},
}


def fetch_page(inst_id: str, after_ms: int, attempts: int = 6) -> dict:
    query = urllib.parse.urlencode({"instId": inst_id, "bar": "1H", "after": after_ms, "limit": PAGE})
    url = f"{ENDPOINT}?{query}"
    last_error: Exception | None = None
    for attempt in range(attempts):
        try:
            request = urllib.request.Request(url, headers={"User-Agent": USER_AGENT, "Accept": "application/json"})
            with urllib.request.urlopen(request, timeout=30) as response:
                payload = json.loads(response.read().decode("utf-8"))
            if payload.get("code") != "0":
                raise RuntimeError(f"OKX returned code={payload.get('code')} msg={payload.get('msg')}")
            return payload
        except Exception as error:  # network hiccup or rate limit: back off and retry the same page
            last_error = error
            time.sleep(1.5 * (attempt + 1))
    raise RuntimeError(f"OKX request failed after {attempts} attempts: {last_error}")


def fetch_instrument(inst_id: str) -> list[tuple[int, str, str, str, str, str]]:
    start_ms = int(START.timestamp() * 1000)
    end_ms = int(END.timestamp() * 1000)
    cursor = end_ms
    rows: dict[int, list[str]] = {}
    calls = 0
    while cursor > start_ms:
        payload = fetch_page(inst_id, cursor)
        data = payload.get("data") or []
        calls += 1
        if not data:
            break
        oldest = None
        for candle in data:
            open_ms = int(candle[0])
            if oldest is None or open_ms < oldest:
                oldest = open_ms
            if candle[8] != "1":  # candle not confirmed as closed by the venue
                continue
            if start_ms <= open_ms < end_ms:
                rows[open_ms] = candle
        if oldest is None or oldest >= cursor:
            break
        cursor = oldest
        time.sleep(SLEEP_S)

    expected = (end_ms - start_ms) // STEP_MS
    missing = [start_ms + i * STEP_MS for i in range(expected) if (start_ms + i * STEP_MS) not in rows]
    if missing:
        first = dt.datetime.fromtimestamp(missing[0] / 1000, dt.timezone.utc).isoformat()
        raise RuntimeError(f"{inst_id}: {len(missing)} hourly candle(s) missing; first missing open time {first}")

    out = []
    for i in range(expected):
        open_ms = start_ms + i * STEP_MS
        candle = rows[open_ms]
        out.append((open_ms + STEP_MS, candle[1], candle[2], candle[3], candle[4], candle[5]))
    print(f"{inst_id}: {len(out)} candles in {calls} page request(s)", file=sys.stderr)
    return out


def main() -> int:
    parser = argparse.ArgumentParser(description="Fetch and verify the OKX hourly candles for lxp4-volband-pullback.")
    parser.add_argument("--out", default="./data", help="directory to write the two CSV files into (default: ./data)")
    args = parser.parse_args()
    os.makedirs(args.out, exist_ok=True)

    ok = True
    for label, spec in INSTRUMENTS.items():
        try:
            rows = fetch_instrument(spec["okx_inst_id"])
        except Exception as error:
            print(f"{label}: FAILED to fetch: {error}", file=sys.stderr)
            ok = False
            continue

        path = os.path.join(args.out, f"{label}-1h.csv")
        with open(path, "w", newline="", encoding="utf-8") as handle:
            writer = csv.writer(handle, lineterminator="\n")
            writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
            writer.writerows(rows)
        with open(path, "rb") as handle:
            digest = hashlib.sha256(handle.read()).hexdigest()
        status = "MATCH" if digest == spec["sha256"] else "MISMATCH"
        if digest != spec["sha256"]:
            ok = False
        print(f"{label}: wrote {path} ({len(rows)} bars) sha256={digest} {status} (expected {spec['sha256']})")

    if ok:
        print("All files match the checksums recorded in checksums.txt.")
        return 0
    print("Checksum verification FAILED - the downloaded data differs from the recorded dataset.", file=sys.stderr)
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
