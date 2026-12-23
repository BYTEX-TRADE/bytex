"""Download OKX spot historical candles via the public REST API and write one CSV for Bytex catalog import.

Source: https://www.okx.com/api/v5/market/history-candles (OKX public v5 REST endpoint, no API key required).
Bars are stamped at their close time in UTC (OKX returns bar open time, so bar duration is added).
Only confirmed candles (confirm == "1") inside [start, end) UTC are kept. Gaps are reported and not filled.
Standard library only.

Usage:
    python fetch_data.py <out.csv> [instId=SOL-USDT] [bar=4H] [start=2024-12-01] [end=2026-12-01]
"""

import csv
import datetime as dt
import hashlib
import json
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

BASE_URL = "https://www.okx.com/api/v5/market/history-candles"
USER_AGENT = "bytex-community-strategy-fetch/1.0"
REQUEST_PAUSE_SECONDS = 0.25
MAX_RETRIES = 3


def parse_utc_ms(date_str: str) -> int:
    text = date_str.strip()
    if text.endswith("Z"):
        text = text[:-1] + "+00:00"
    if "T" in text:
        parsed = dt.datetime.fromisoformat(text)
    else:
        parsed = dt.datetime.strptime(text, "%Y-%m-%d")
    if parsed.tzinfo is None:
        parsed = parsed.replace(tzinfo=dt.timezone.utc)
    else:
        parsed = parsed.astimezone(dt.timezone.utc)
    return int(parsed.timestamp() * 1000)


def parse_bar_ms(bar: str) -> int:
    units = {
        "m": 60_000,
        "H": 3_600_000,
        "D": 86_400_000,
    }
    if len(bar) < 2 or bar[-1] not in units:
        raise SystemExit(f"Unsupported bar interval: {bar!r} (expected e.g. 1H, 4H, 15m, 1D)")
    count = int(bar[:-1])
    if count <= 0:
        raise SystemExit(f"Bar interval must be positive: {bar!r}")
    return count * units[bar[-1]]


def fetch_page(inst_id: str, bar: str, after_ms: int) -> list:
    query = urllib.parse.urlencode(
        {"instId": inst_id, "bar": bar, "limit": "100", "after": str(after_ms)}
    )
    url = f"{BASE_URL}?{query}"
    req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
    last_error = None
    for attempt in range(1, MAX_RETRIES + 1):
        try:
            with urllib.request.urlopen(req, timeout=30) as resp:
                payload = json.loads(resp.read().decode("utf-8"))
            if payload.get("code") != "0":
                raise RuntimeError(
                    f"OKX API returned code={payload.get('code')} msg={payload.get('msg')}"
                )
            return payload.get("data", [])
        except (urllib.error.URLError, urllib.error.HTTPError, TimeoutError, RuntimeError, ValueError) as exc:
            last_error = exc
            if attempt < MAX_RETRIES:
                time.sleep(1.5 * attempt)
    raise SystemExit(f"Failed to fetch after={after_ms} after {MAX_RETRIES} attempts: {last_error}")


def fmt_iso_ms(ts_ms: int) -> str:
    return dt.datetime.fromtimestamp(ts_ms / 1000, tz=dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def main() -> None:
    if len(sys.argv) < 2:
        raise SystemExit(
            "Usage: python fetch_data.py <out.csv> [instId=SOL-USDT] [bar=4H] [start=2024-12-01] [end=2026-12-01]"
        )

    out_path = sys.argv[1]
    inst_id = sys.argv[2] if len(sys.argv) > 2 else "SOL-USDT"
    bar = sys.argv[3] if len(sys.argv) > 3 else "4H"
    start_str = sys.argv[4] if len(sys.argv) > 4 else "2024-12-01"
    end_str = sys.argv[5] if len(sys.argv) > 5 else "2026-12-01"

    bar_ms = parse_bar_ms(bar)
    start_ms = parse_utc_ms(start_str)
    end_ms = parse_utc_ms(end_str)
    if end_ms <= start_ms:
        raise SystemExit(f"end ({end_str}) must be after start ({start_str})")

    cursor = end_ms
    seen: dict[int, tuple[int, str, str, str, str, str]] = {}

    while True:
        page = fetch_page(inst_id, bar, cursor)
        if not page:
            break
        oldest_ts = None
        for entry in page:
            ts = int(entry[0])
            if oldest_ts is None or ts < oldest_ts:
                oldest_ts = ts
            confirm = entry[8] if len(entry) > 8 else "1"
            if confirm != "1":
                continue
            if start_ms <= ts < end_ms:
                close_ts = ts + bar_ms
                row = (close_ts, entry[1], entry[2], entry[3], entry[4], entry[5])
                if close_ts in seen and seen[close_ts] != row:
                    raise SystemExit(f"Conflicting duplicate bar at close timestamp {close_ts}")
                seen[close_ts] = row
        if oldest_ts is None or oldest_ts < start_ms or oldest_ts >= cursor:
            break
        cursor = oldest_ts
        time.sleep(REQUEST_PAUSE_SECONDS)

    rows = [seen[k] for k in sorted(seen.keys())]
    if not rows:
        raise SystemExit("No candles returned for the requested window.")

    for prev, curr in zip(rows, rows[1:]):
        if curr[0] == prev[0]:
            raise SystemExit(f"Duplicate bar at {curr[0]}")

    with open(out_path, "w", newline="", encoding="utf-8") as fh:
        writer = csv.writer(fh, lineterminator="\n")
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        writer.writerows(rows)

    with open(out_path, "rb") as fh:
        digest = hashlib.sha256(fh.read()).hexdigest()

    gaps = sum(1 for a, b in zip(rows, rows[1:]) if b[0] - a[0] != bar_ms)
    print(
        f"{len(rows)} bars, {gaps} gaps, first {fmt_iso_ms(rows[0][0])}, last {fmt_iso_ms(rows[-1][0])}, sha256 {digest}"
    )


if __name__ == "__main__":
    main()
