#!/usr/bin/env python3
"""Download and convert Binance Vision USD-M perpetual hourly klines and funding rates.

The script verifies every monthly zip against the .CHECKSUM file published beside it,
converts kline timestamps from bar-open to bar-close time, and writes a manifest with
row counts and SHA-256 digests of the generated CSV files.
"""

import argparse
import csv
import hashlib
import io
import json
import sys
import urllib.request
import zipfile
from datetime import datetime, timezone
from decimal import Decimal
from pathlib import Path

BASE = "https://data.binance.vision/data/futures/um/monthly"
USER_AGENT = "bytex-community-strategy-data-prep/1.0"


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def fetch(url: str) -> bytes:
    req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
    with urllib.request.urlopen(req, timeout=30) as response:
        return response.read()


def month_range(start: str, end: str):
    y, m = map(int, start.split("-"))
    ey, em = map(int, end.split("-"))
    while (y, m) <= (ey, em):
        yield y, m
        m += 1
        if m == 13:
            y += 1
            m = 1


def verified_zip(url: str) -> tuple[bytes, str]:
    archive = fetch(url)
    checksum_text = fetch(url + ".CHECKSUM").decode("ascii").strip()
    expected = checksum_text.split()[0].lower()
    actual = sha256_bytes(archive)
    if actual != expected:
        raise ValueError(f"SHA-256 mismatch for {url}: expected {expected}, got {actual}")
    return archive, actual


def csv_rows_from_zip(archive: bytes):
    with zipfile.ZipFile(io.BytesIO(archive)) as zf:
        names = [n for n in zf.namelist() if n.lower().endswith(".csv")]
        if len(names) != 1:
            raise ValueError(f"expected one CSV in archive, found {names}")
        with zf.open(names[0]) as f:
            yield from csv.DictReader(io.TextIOWrapper(f, encoding="ascii"))


def to_milliseconds(raw: str) -> int:
    value = int(raw)
    if value >= 10**15:  # Binance Vision switched newer kline archives to microseconds.
        return value // 1000
    return value


def iso_from_ms(ms: int) -> str:
    return datetime.fromtimestamp(ms / 1000, tz=timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", type=Path, required=True, help="output data directory")
    parser.add_argument("--start-month", default="2024-01")
    parser.add_argument("--end-month", default="2026-11")
    parser.add_argument("--symbol", default="BTCUSDT")
    parser.add_argument("--interval", default="4h")
    args = parser.parse_args()

    args.out.mkdir(parents=True, exist_ok=True)
    interval_ms = int(args.interval[:-1]) * 60 * 60 * 1000
    if not args.interval.endswith("h") or interval_ms <= 0:
        raise ValueError("this converter currently expects an hourly interval such as 4h")

    bars = []
    funding = []
    sources = []

    for year, month in month_range(args.start_month, args.end_month):
        stamp = f"{year}-{month:02d}"

        kline_url = f"{BASE}/klines/{args.symbol}/{args.interval}/{args.symbol}-{args.interval}-{stamp}.zip"
        archive, digest = verified_zip(kline_url)
        month_rows = 0
        for row in csv_rows_from_zip(archive):
            open_ms = to_milliseconds(row["open_time"])
            close_ms = open_ms + interval_ms
            bars.append(
                {
                    "timestamp": iso_from_ms(close_ms),
                    "open": row["open"],
                    "high": row["high"],
                    "low": row["low"],
                    "close": row["close"],
                    "volume": row["volume"],
                    "sort_ms": close_ms,
                }
            )
            month_rows += 1
        sources.append({"kind": "bars", "month": stamp, "url": kline_url, "zipSha256": digest, "rows": month_rows})

        funding_url = f"{BASE}/fundingRate/{args.symbol}/{args.symbol}-fundingRate-{stamp}.zip"
        archive, digest = verified_zip(funding_url)
        month_rows = 0
        for row in csv_rows_from_zip(archive):
            funding_ms = int(row["calc_time"])
            funding.append(
                {
                    "timestamp_ms": funding_ms,
                    "rate": row["last_funding_rate"],
                    "interval_hours": int(row["funding_interval_hours"]),
                }
            )
            month_rows += 1
        sources.append({"kind": "funding", "month": stamp, "url": funding_url, "zipSha256": digest, "rows": month_rows})

    bars.sort(key=lambda r: r["sort_ms"])
    funding.sort(key=lambda r: r["timestamp_ms"])
    if len({r["sort_ms"] for r in bars}) != len(bars):
        raise ValueError("duplicate bar close timestamps")
    if len({r["timestamp_ms"] for r in funding}) != len(funding):
        raise ValueError("duplicate funding timestamps")

    bars_path = args.out / f"{args.symbol.lower()}-perp-{args.interval}-close-stamped.csv"
    with bars_path.open("w", newline="", encoding="ascii") as f:
        writer = csv.writer(f)
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for row in bars:
            writer.writerow([row["timestamp"], row["open"], row["high"], row["low"], row["close"], row["volume"]])

    funding_path = args.out / f"{args.symbol.lower()}-perp-funding.csv"
    with funding_path.open("w", newline="", encoding="ascii") as f:
        writer = csv.writer(f)
        writer.writerow(["timestamp_ms", "rate", "interval_hours"])
        for row in funding:
            writer.writerow([row["timestamp_ms"], row["rate"], row["interval_hours"]])

    manifest = {
        "dataset": f"Binance USD-M perpetual {args.symbol} {args.interval} close-stamped bars and realized funding rates",
        "startMonth": args.start_month,
        "endMonth": args.end_month,
        "barRows": len(bars),
        "fundingRows": len(funding),
        "firstBarClose": bars[0]["timestamp"] if bars else None,
        "lastBarClose": bars[-1]["timestamp"] if bars else None,
        "firstFundingMs": funding[0]["timestamp_ms"] if funding else None,
        "lastFundingMs": funding[-1]["timestamp_ms"] if funding else None,
        "files": {
            bars_path.name: sha256_file(bars_path),
            funding_path.name: sha256_file(funding_path),
        },
        "sources": sources,
    }
    manifest_path = args.out / "manifest.json"
    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")

    print(f"bars    {len(bars):5d} rows  {bars_path}  sha256 {manifest['files'][bars_path.name]}")
    print(f"funding {len(funding):5d} rows  {funding_path}  sha256 {manifest['files'][funding_path.name]}")
    print(f"manifest written to {manifest_path}")
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except Exception as exc:
        print(f"error: {exc}", file=sys.stderr)
        raise SystemExit(1)
