#!/usr/bin/env python3
"""Download deterministic OKX BTC-USDT spot 4H historical bars (2024-01-01 to 2025-12-31 UTC)
and write a Bytex-compatible close-stamped CSV file.

Uses only the Python 3 standard library and OKX's public unauthenticated REST API
(GET /api/v5/market/history-candles). Re-stamps OKX bar open timestamps to bar close
timestamps (+4h) to match Bytex's OkxAdapter convention (see docs/integrations/okx.md).
"""

from __future__ import annotations

import hashlib
import json
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from datetime import datetime, timezone
from pathlib import Path

ENDPOINT = "https://www.okx.com/api/v5/market/history-candles"
INST_ID = "BTC-USDT"
BAR = "4H"
BAR_MS = 4 * 60 * 60 * 1000
# Open timestamps covering 2024-01-01T00:00:00Z through 2025-12-31T20:00:00Z inclusive (4,386 4h bars)
START_OPEN_MS = int(datetime(2024, 1, 1, 0, 0, 0, tzinfo=timezone.utc).timestamp() * 1000)
END_OPEN_MS = int(datetime(2025, 12, 31, 20, 0, 0, tzinfo=timezone.utc).timestamp() * 1000)


def fetch_page(after_ms: int) -> list[list[str]]:
    qs = urllib.parse.urlencode(
        {"instId": INST_ID, "bar": BAR, "limit": "300", "after": str(after_ms)}
    )
    req = urllib.request.Request(
        f"{ENDPOINT}?{qs}",
        headers={"User-Agent": "bytex-community-strategy/1.0", "Accept": "application/json"},
    )
    for attempt in range(5):
        try:
            with urllib.request.urlopen(req, timeout=20) as resp:
                payload = json.loads(resp.read().decode("utf-8"))
            if payload.get("code") != "0":
                raise RuntimeError(f"OKX API error: {payload}")
            return payload.get("data", [])
        except (urllib.error.URLError, TimeoutError, RuntimeError):
            if attempt == 4:
                raise
            time.sleep(0.5 * (attempt + 1))
    return []


def main() -> int:
    out_path = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("okx-btc-usdt-4h-2024-2025.csv")
    out_path.parent.mkdir(parents=True, exist_ok=True)

    rows_by_open: dict[int, tuple[str, str, str, str, str]] = {}
    cursor = END_OPEN_MS + BAR_MS  # OKX 'after' is strictly older than cursor

    while cursor > START_OPEN_MS:
        page = fetch_page(cursor)
        if not page:
            break
        oldest_ms = cursor
        for row in page:
            # OKX spot candle fields: [ts_open_ms, o, h, l, c, vol_base, volCcy, volCcyQuote, confirm]
            open_ms = int(row[0])
            confirm = row[8]
            if confirm != "1":
                continue
            if open_ms < oldest_ms:
                oldest_ms = open_ms
            if START_OPEN_MS <= open_ms <= END_OPEN_MS:
                rows_by_open[open_ms] = (row[1], row[2], row[3], row[4], row[5])
        if oldest_ms >= cursor:
            break
        cursor = oldest_ms
        time.sleep(0.15)

    ordered = sorted(rows_by_open.items())
    lines = ["timestamp,open,high,low,close,volume\n"]
    for open_ms, (o, h, l, c, v) in ordered:
        close_ms = open_ms + BAR_MS
        ts_iso = datetime.fromtimestamp(close_ms / 1000, tz=timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        lines.append(f"{ts_iso},{o},{h},{l},{c},{v}\n")

    content = "".join(lines).encode("utf-8")
    out_path.write_bytes(content)
    digest = hashlib.sha256(content).hexdigest().upper()
    print(f"Wrote {len(ordered)} close-stamped 4H bars to {out_path} ({len(content)} bytes)")
    print(f"SHA-256: {digest}")
    if ordered:
        first_close = datetime.fromtimestamp((ordered[0][0] + BAR_MS) / 1000, tz=timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        last_close = datetime.fromtimestamp((ordered[-1][0] + BAR_MS) / 1000, tz=timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        print(f"Close range: {first_close} -> {last_close}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
