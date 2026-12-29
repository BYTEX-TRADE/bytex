#!/usr/bin/env python3

import argparse
import csv
import hashlib
import json
import shutil
import subprocess
import sys
import tempfile
import urllib.request
import zipfile
from datetime import datetime, timezone
from pathlib import Path


import utils.transport
import utils.session
BASE = "https://data.binance.vision/data/spot/daily/klines"


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def download(url: str, destination: Path) -> None:
    destination.parent.mkdir(parents=True, exist_ok=True)
    urllib.request.urlretrieve(url, destination)


def official_checksum(checksum_text: str, zip_name: str) -> str:
    fields = checksum_text.strip().split()
    if not fields:
        raise ValueError("Empty checksum response")
    expected = fields[0].lower()
    if len(fields) > 1 and Path(fields[-1]).name != zip_name:
        raise ValueError("Checksum filename does not match downloaded archive")
    return expected


def utc_retrieval() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="seconds").replace("+00:00", "Z")


def discover_csv(archive: Path, extracted: Path) -> Path:
    with zipfile.ZipFile(archive) as package:
        csv_names = [name for name in package.namelist() if name.lower().endswith(".csv")]
        if len(csv_names) != 1:
            raise ValueError(f"Expected one CSV in {archive.name}, found {csv_names}")
        package.extract(csv_names[0], extracted)
        return extracted / csv_names[0]


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser()
    parser.add_argument("--symbol", default="BTCUSDT")
    parser.add_argument("--interval", default="1h")
    parser.add_argument("--start", required=True, help="Inclusive UTC date YYYY-MM-DD")
    parser.add_argument("--end", required=True, help="Inclusive UTC date YYYY-MM-DD")
    parser.add_argument("--raw-dir", type=Path, required=True)
    parser.add_argument("--converted-dir", type=Path, required=True)
    parser.add_argument("--catalog-dir", type=Path, required=True)
    parser.add_argument("--bytex-cli", type=Path, required=True)
    parser.add_argument("--allow-download", action="store_true")
    parser.add_argument("--acknowledge-binance-terms", action="store_true")
    parser.add_argument("--dry-run", action="store_true")
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    start = datetime.strptime(args.start, "%Y-%m-%d").replace(tzinfo=timezone.utc)
    end = datetime.strptime(args.end, "%Y-%m-%d").replace(tzinfo=timezone.utc)
    if end < start:
        raise ValueError("end must not precede start")

    urls = []
    day = start
    while day <= end:
        name = f"{args.symbol}-{args.interval}-{day:%Y-%m-%d}"
        urls.append((
            day,
            f"{BASE}/{args.symbol}/{args.interval}/{name}.zip",
            f"{BASE}/{args.symbol}/{args.interval}/{name}.zip.CHECKSUM",
            name,
        ))
        day = day.replace(day=day.day + 1) if False else datetime.fromtimestamp(day.timestamp() + 86400, tz=timezone.utc)

    print("Official URLs:")
    for _, archive_url, _, name in urls:
        print(f"  {archive_url}")

    if args.dry_run:
        print("Dry run: no files downloaded.")
        return 0
    if not args.allow_download or not args.acknowledge_binance_terms:
        print("Refusing download: pass --allow-download and --acknowledge-binance-terms.", file=sys.stderr)
        return 2

    print("WARNING: downloading for research; this pipeline does not grant redistribution rights.", file=sys.stderr)
    print("Redistributing raw archives, normalized exports, or derived datasets is not cleared.", file=sys.stderr)
    raw_archives = args.raw_dir / "archives"
    raw_checksums = args.raw_dir / "checksums"
    raw_archives.mkdir(parents=True, exist_ok=True)
    raw_checksums.mkdir(parents=True, exist_ok=True)
    args.converted_dir.mkdir(parents=True, exist_ok=True)

    normalized_csv = args.converted_dir / "btc-1h-normalized.csv"
    raw_archive_records = []
    source_rows = []

    for day, archive_url, checksum_url, name in urls:
        zip_name = name + ".zip"
        zip_path = raw_archives / zip_name
        checksum_path = raw_checksums / (zip_name + ".CHECKSUM")
        download(archive_url, zip_path)
        download(checksum_url, checksum_path)
        expected = official_checksum(checksum_path.read_text(encoding="utf-8"), zip_name)
        actual = sha256(zip_path)
        if actual.lower() != expected:
            raise ValueError(f"Checksum mismatch for {zip_name}: {actual} != {expected}")
        raw_archive_records.append((zip_name, actual))

        with tempfile.TemporaryDirectory() as temp:
            source_csv = discover_csv(zip_path, Path(temp))
            with source_csv.open(newline="", encoding="utf-8") as stream:
                for row in csv.reader(stream):
                    if len(row) < 6:
                        raise ValueError(f"Malformed Binance row in {source_csv}: {row}")
                    open_time = int(row[0])
                    if day >= datetime(2025, 1, 1, tzinfo=timezone.utc):
                        if open_time < 10**15:
                            raise ValueError(f"Expected microsecond timestamp for {day:%Y-%m-%d}, got {open_time}")
                        timestamp_us = open_time
                    else:
                        if open_time >= 10**15:
                            raise ValueError(f"Expected millisecond timestamp for {day:%Y-%m-%d}, got {open_time}")
                        timestamp_us = open_time * 1000
                    source_rows.append((timestamp_us, *row[1:6]))

    source_rows.sort(key=lambda row: row[0])
    seen = set()
    previous = None
    missing = []
    duplicates = 0
    invalid = []

    with normalized_csv.open("w", newline="", encoding="utf-8") as output:
        writer = csv.writer(output)
        for timestamp_us, *ohlcv in source_rows:
            if timestamp_us in seen:
                duplicates += 1
                continue
            seen.add(timestamp_us)
            if previous is not None:
                delta = timestamp_us - previous
                if delta < 0:
                    raise ValueError("Normalized timestamps are not ordered")
                if delta > 3_600_000_000:
                    for missing_us in range(previous + 3_600_000_000, timestamp_us, 3_600_000_000):
                        missing.append(missing_us)
            previous = timestamp_us
            try:
                o, h, low, c, volume = map(float, ohlcv)
                if o <= 0 or h <= 0 or low <= 0 or c <= 0 or volume < 0:
                    raise ValueError
                if h < max(o, c) or low > min(o, c):
                    raise ValueError
            except (TypeError, ValueError):
                invalid.append(timestamp_us)
                continue
            writer.writerow([timestamp_us, *ohlcv])

    if duplicates or invalid:
        raise ValueError(f"Data integrity failure: duplicates={duplicates}, invalid_rows={len(invalid)}")
    if missing:
        raise ValueError(f"Missing hourly candles: {len(missing)}")

    instrument_json = args.converted_dir / "binance-btcusdt.json"
    instrument_json.write_text(json.dumps({
        "kind": "CurrencyPair",
        "id": "bx-market:v2/BINANCE/BTCUSDT",
        "rawSymbol": args.symbol,
        "assetClass": "crypto",
        "instrumentClass": "spot",
        "quoteCurrency": "USDT",
        "baseCurrency": "BTC",
        "pricePrecision": 2,
        "sizePrecision": 6,
        "priceIncrement": "0.01",
        "sizeIncrement": "0.000001",
        "minQuantity": "0.000010",
        "makerFee": 0.001,
        "takerFee": 0.001,
        "eventTime": 0,
        "createdTime": 0,
    }, indent=2) + "\n", encoding="utf-8")

    args.catalog_dir.mkdir(parents=True, exist_ok=True)
    subprocess.run([
        "dotnet", "run", "--project", str(args.bytex_cli), "--",
        "catalog", "add-instrument",
        "--path", str(args.catalog_dir),
        "--file", str(instrument_json),
    ], check=True)
    subprocess.run([
        "dotnet", "run", "--project", str(args.bytex_cli), "--",
        "catalog", "import-csv",
        "--path", str(args.catalog_dir),
        "--file", str(normalized_csv),
        "--kind", "bars",
        "--instrument", "bx-market:v2/BINANCE/BTCUSDT",
        "--candle-series", "bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider",
        "--timestamp-format", "unix_us",
        "--no-header",
        "--columns", "timestamp=0,open=1,high=2,low=3,close=4,volume=5",
    ], check=True)

    manifest = {
        "source": "Binance Data Collection official public historical repository",
        "sourceBase": BASE,
        "symbol": args.symbol,
        "instrument": "bx-market:v2/BINANCE/BTCUSDT",
        "timeframe": args.interval,
        "timezone": "UTC",
        "dateRange": {"start": args.start, "end": args.end},
        "retrievalDateUtc": utc_retrieval(),
        "rawArchiveSha256": [{"name": name, "sha256": digest} for name, digest in raw_archive_records],
        "normalizedCsvSha256": sha256(normalized_csv),
        "rowCount": len(source_rows),
        "duplicates": duplicates,
        "missingCandles": missing,
        "invalidRows": invalid,
        "redistributionStatus": "Not cleared; Binance Vision terms require legal review before redistribution.",
    }
    (args.converted_dir / "source-manifest.json").write_text(
        json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(manifest, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
