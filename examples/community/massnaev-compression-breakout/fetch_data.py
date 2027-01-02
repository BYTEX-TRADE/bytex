#!/usr/bin/env python3
"""Download public OKX ETH-USDT 4h spot candles and write a deterministic CSV.

Uses only the Python standard library. No API keys. The CSV is the exact input
the catalog import expects: timestamp,open,high,low,close,volume with unix
milliseconds. Incomplete candles (OKX confirm flag 0) are dropped. The script
fails if bars are missing, duplicated, out of order, or internally inconsistent.

Also writes a Bytex instrument definition built from the live public instrument
record plus the engine's published OKX spot fee rates.
"""

from __future__ import annotations

import argparse
import csv
import hashlib
import json
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from datetime import datetime, timezone
from decimal import Decimal, InvalidOperation
from pathlib import Path

OKX_HISTORY = "https://www.okx.com/api/v5/market/history-candles"
OKX_INSTRUMENTS = "https://www.okx.com/api/v5/public/instruments"
USER_AGENT = "bytex-community-strategy/massnaev-compression-breakout"
BAR_MS = 4 * 60 * 60 * 1000
DEFAULT_START = "2024-12-01T00:00:00Z"
DEFAULT_END = "2026-12-01T00:00:00Z"
DEFAULT_INST = "ETH-USDT"
# Matches Bytex.Adapters.Okx.OkxFees: the venue publishes no per-instrument fee.
SPOT_MAKER = Decimal("0.0008")
SPOT_TAKER = Decimal("0.001")


def parse_utc(text: str) -> datetime:
    value = text.strip()
    if value.endswith("Z"):
        value = value[:-1] + "+00:00"
    dt = datetime.fromisoformat(value)
    if dt.tzinfo is None:
        dt = dt.replace(tzinfo=timezone.utc)
    return dt.astimezone(timezone.utc)


def ms(dt: datetime) -> int:
    return int(dt.timestamp() * 1000)


def http_get(url: str, params: dict[str, str], retries: int = 6) -> dict:
    query = urllib.parse.urlencode(params)
    request = urllib.request.Request(
        f"{url}?{query}",
        headers={"User-Agent": USER_AGENT, "Accept": "application/json"},
    )
    last_error: Exception | None = None
    for attempt in range(retries):
        try:
            with urllib.request.urlopen(request, timeout=30) as response:
                payload = json.loads(response.read().decode("utf-8"))
            if str(payload.get("code")) != "0":
                raise RuntimeError(f"OKX error {payload.get('code')}: {payload.get('msg')}")
            return payload
        except (urllib.error.URLError, TimeoutError, RuntimeError, json.JSONDecodeError) as exc:
            last_error = exc
            time.sleep(min(2 ** attempt, 16))
    raise RuntimeError(f"GET {url} failed after {retries} attempts: {last_error}")


def decimal_text(value: str) -> str:
    try:
        number = Decimal(value)
    except InvalidOperation as exc:
        raise ValueError(f"not a decimal: {value!r}") from exc
    if not number.is_finite():
        raise ValueError(f"non-finite decimal: {value!r}")
    text = format(number, "f")
    if "." in text:
        text = text.rstrip("0").rstrip(".")
    return text if text else "0"


def precision_of(increment: Decimal) -> int:
    text = format(increment, "f")
    if "." not in text:
        return 0
    return len(text.split(".", 1)[1].rstrip("0"))


def fetch_instrument(inst_id: str) -> dict:
    payload = http_get(OKX_INSTRUMENTS, {"instType": "SPOT", "instId": inst_id})
    rows = payload.get("data") or []
    if len(rows) != 1:
        raise RuntimeError(f"expected one SPOT instrument for {inst_id}, got {len(rows)}")
    row = rows[0]
    if row.get("state") != "live":
        raise RuntimeError(f"{inst_id} is not live: {row.get('state')}")
    tick = Decimal(row["tickSz"])
    lot = Decimal(row["lotSz"])
    minimum = Decimal(row["minSz"])
    price_precision = precision_of(tick)
    size_precision = precision_of(lot)
    quote = row["quoteCcy"]
    base = row["baseCcy"]
    definition = {
        "kind": "CurrencyPair",
        "id": f"bx-market:v2/OKX/{inst_id}",
        "rawSymbol": inst_id,
        "assetClass": "crypto",
        "instrumentClass": "spot",
        "quoteCurrency": quote,
        "baseCurrency": base,
        "settlementCurrency": quote,
        "pricePrecision": price_precision,
        "sizePrecision": size_precision,
        "priceIncrement": decimal_text(row["tickSz"]),
        "sizeIncrement": decimal_text(row["lotSz"]),
        "minQuantity": decimal_text(row["minSz"]),
        "makerFee": float(SPOT_MAKER),
        "takerFee": float(SPOT_TAKER),
        "marginInit": 0,
        "marginMaint": 0,
        "eventTime": 0,
        "createdTime": 0,
    }
    if minimum <= 0 or tick <= 0 or lot <= 0:
        raise RuntimeError(f"invalid increments for {inst_id}: tick={tick} lot={lot} min={minimum}")
    return definition


def fetch_bars(inst_id: str, start_ms: int, end_ms: int) -> list[tuple[int, str, str, str, str, str]]:
    collected: dict[int, tuple[int, str, str, str, str, str]] = {}
    cursor = end_ms
    pages = 0
    while True:
        pages += 1
        payload = http_get(
            OKX_HISTORY,
            {
                "instId": inst_id,
                "bar": "4H",
                "after": str(cursor),
                "limit": "100",
            },
        )
        rows = payload.get("data") or []
        if not rows:
            break
        oldest = None
        for row in rows:
            if len(row) < 9:
                raise RuntimeError(f"short candle row: {row!r}")
            ts = int(row[0])
            oldest = ts if oldest is None else min(oldest, ts)
            confirm = row[8]
            if confirm != "1":
                continue
            if ts < start_ms or ts >= end_ms:
                continue
            collected[ts] = (
                ts,
                decimal_text(row[1]),
                decimal_text(row[2]),
                decimal_text(row[3]),
                decimal_text(row[4]),
                decimal_text(row[5]),
            )
        if oldest is None:
            break
        if oldest <= start_ms:
            break
        if oldest >= cursor:
            raise RuntimeError(f"pagination stalled at cursor {cursor}, oldest {oldest}")
        cursor = oldest
        time.sleep(0.12)
        if pages > 200:
            raise RuntimeError("too many pages; refusing to continue")
    bars = [collected[ts] for ts in sorted(collected)]
    if not bars:
        raise RuntimeError("no confirmed candles in the requested window")
    return bars


def verify(bars: list[tuple[int, str, str, str, str, str]], start_ms: int, end_ms: int) -> None:
    expected = start_ms
    seen: set[int] = set()
    for index, (ts, open_, high, low, close, volume) in enumerate(bars):
        if ts in seen:
            raise RuntimeError(f"duplicate timestamp {ts}")
        seen.add(ts)
        if ts != expected:
            missing = (ts - expected) // BAR_MS
            raise RuntimeError(
                f"gap or misalignment at bar {index}: expected {expected}, got {ts} ({missing} missing)"
            )
        o, h, l, c, v = map(Decimal, (open_, high, low, close, volume))
        if min(o, h, l, c) <= 0:
            raise RuntimeError(f"non-positive price at {ts}")
        if v < 0:
            raise RuntimeError(f"negative volume at {ts}")
        if h < max(o, c) or l > min(o, c) or h < l:
            raise RuntimeError(f"OHLC inconsistency at {ts}: {open_} {high} {low} {close}")
        expected += BAR_MS
    last_open = bars[-1][0]
    if last_open + BAR_MS != end_ms:
        raise RuntimeError(
            f"series does not end on the requested boundary: last open {last_open}, end {end_ms}"
        )


def write_csv(path: Path, bars: list[tuple[int, str, str, str, str, str]]) -> str:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", encoding="utf-8", newline="\n") as handle:
        writer = csv.writer(handle, lineterminator="\n")
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for row in bars:
            writer.writerow(row)
    digest = hashlib.sha256(path.read_bytes()).hexdigest()
    return digest


def write_json(path: Path, payload: dict) -> str:
    path.parent.mkdir(parents=True, exist_ok=True)
    text = json.dumps(payload, indent=2, sort_keys=False) + "\n"
    path.write_text(text, encoding="utf-8")
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--inst-id", default=DEFAULT_INST)
    parser.add_argument("--start", default=DEFAULT_START, help="inclusive UTC open time")
    parser.add_argument("--end", default=DEFAULT_END, help="exclusive UTC boundary")
    parser.add_argument(
        "--out-dir",
        default="data/massnaev-compression-breakout",
        help="directory for the CSV, instrument JSON and checksum file (gitignored at /data/)",
    )
    args = parser.parse_args(argv)

    start = parse_utc(args.start)
    end = parse_utc(args.end)
    start_ms = ms(start)
    end_ms = ms(end)
    if start_ms % BAR_MS or end_ms % BAR_MS:
        raise SystemExit("start and end must land on 4h UTC boundaries")
    if end_ms <= start_ms:
        raise SystemExit("end must be after start")

    out_dir = Path(args.out_dir)
    csv_path = out_dir / "okx-eth-usdt-4h.csv"
    instrument_path = out_dir / "okx-eth-usdt.json"
    checksum_path = out_dir / "SHA256SUMS"

    instrument = fetch_instrument(args.inst_id)
    bars = fetch_bars(args.inst_id, start_ms, end_ms)
    verify(bars, start_ms, end_ms)
    csv_hash = write_csv(csv_path, bars)
    instrument_hash = write_json(instrument_path, instrument)
    checksum_path.write_text(
        f"{csv_hash}  {csv_path.name}\n{instrument_hash}  {instrument_path.name}\n",
        encoding="utf-8",
    )

    print(f"instrument: {instrument['id']}")
    print(f"bars: {len(bars)}")
    print(f"first: {bars[0][0]} ({datetime.fromtimestamp(bars[0][0] / 1000, tz=timezone.utc).isoformat()})")
    print(f"last:  {bars[-1][0]} ({datetime.fromtimestamp(bars[-1][0] / 1000, tz=timezone.utc).isoformat()})")
    print(f"csv: {csv_path}")
    print(f"sha256 csv: {csv_hash}")
    print(f"instrument json: {instrument_path}")
    print(f"sha256 instrument: {instrument_hash}")
    print(f"checksums: {checksum_path}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
