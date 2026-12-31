#!/usr/bin/env python3
"""
Reproducible Binance Public Vision BTCUSDT 15m downloader & BYTEX catalog builder.

Downloads official monthly spot kline archives + .CHECKSUM SHA-256 files for:
  - 2024 (In-Sample calibration split: 2024-01 .. 2024-12)
  - 2025 (Primary Out-of-Sample split: 2025-01 .. 2025-12)
  - 2026 (Untouched Holdout split:     2026-01 .. 2026-11)

Normalizes Binance's post-2025 microsecond timestamps (16-digit) cleanly to unix_ms (13-digit),
verifies strictly increasing timestamps and zero duplicates, writes SHA256SUMS.txt, computes
the 2024 In-Sample median daily BTC volume for VPIN bucket calibration, and imports each split
into a BYTEX Parquet catalog using `bytex catalog`.

Uses Python standard library only (zero external packages).
"""

from __future__ import annotations

import argparse
import csv
import hashlib
import os
import statistics
import subprocess
import sys
import urllib.request
import zipfile
from collections import defaultdict
from datetime import datetime, timezone
from pathlib import Path

BASE_URL = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/15m"
SPLITS: dict[str, list[str]] = {
    "2024": [f"2024-{m:02d}" for m in range(1, 13)],
    "2025": [f"2025-{m:02d}" for m in range(1, 13)],
    "2026": [f"2026-{m:02d}" for m in range(1, 12)],
}


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def download_if_missing(url: str, dest: Path) -> None:
    if dest.exists() and dest.stat().st_size > 0:
        return
    dest.parent.mkdir(parents=True, exist_ok=True)
    req = urllib.request.Request(url, headers={"User-Agent": "bytex-vpin-kelly-repro/1.0"})
    with urllib.request.urlopen(req, timeout=60) as resp, dest.open("wb") as out:
        out.write(resp.read())


def normalize_timestamp_ms(raw_ts: str) -> int:
    val = int(raw_ts.strip())
    # Binance Vision switched spot kline timestamps from milliseconds (13 digits)
    # to microseconds (16 digits) starting January 2025.
    if val > 10**14:
        return val // 1000
    return val


def prepare_split(split_name: str, months: list[str], raw_dir: Path, csv_dir: Path, checksum_rows: list[str]) -> tuple[Path, int, float | None]:
    out_csv = csv_dir / f"btcusdt-15m-{split_name}.csv"
    csv_dir.mkdir(parents=True, exist_ok=True)

    rows_written = 0
    last_ts = -1
    daily_vol: dict[str, float] = defaultdict(float)

    with out_csv.open("w", newline="", encoding="utf-8") as fh:
        writer = csv.writer(fh)
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])

        for ym in months:
            zip_name = f"BTCUSDT-15m-{ym}.zip"
            chk_name = f"{zip_name}.CHECKSUM"
            zip_path = raw_dir / zip_name
            chk_path = raw_dir / chk_name

            download_if_missing(f"{BASE_URL}/{zip_name}", zip_path)
            download_if_missing(f"{BASE_URL}/{chk_name}", chk_path)

            expected_hash = chk_path.read_text(encoding="utf-8").strip().split()[0].lower()
            actual_hash = sha256_file(zip_path).lower()
            if actual_hash != expected_hash:
                raise RuntimeError(f"SHA-256 mismatch for {zip_name}: expected {expected_hash}, got {actual_hash}")

            checksum_rows.append(f"{actual_hash}  {zip_name}")

            with zipfile.ZipFile(zip_path, "r") as zf:
                csv_members = [n for n in zf.namelist() if n.endswith(".csv")]
                if len(csv_members) != 1:
                    raise RuntimeError(f"Unexpected archive members in {zip_name}: {csv_members}")
                with zf.open(csv_members[0], "r") as member:
                    reader = csv.reader(line.decode("utf-8") for line in member)
                    for row in reader:
                        if not row or not row[0].strip().isdigit():
                            continue
                        ts_ms = normalize_timestamp_ms(row[0])
                        if ts_ms <= last_ts:
                            continue
                        last_ts = ts_ms
                        o, h, l, c, v = row[1].strip(), row[2].strip(), row[3].strip(), row[4].strip(), row[5].strip()
                        writer.writerow([ts_ms, o, h, l, c, v])
                        rows_written += 1
                        if split_name == "2024":
                            day_key = datetime.fromtimestamp(ts_ms / 1000.0, tz=timezone.utc).strftime("%Y-%m-%d")
                            daily_vol[day_key] += float(v)

    csv_hash = sha256_file(out_csv)
    checksum_rows.append(f"{csv_hash}  {out_csv.name}")
    median_daily = statistics.median(daily_vol.values()) if daily_vol else None
    return out_csv, rows_written, median_daily


def run_cli(repo_root: Path, dotnet_exe: str, args: list[str]) -> None:
    cmd = [dotnet_exe, "run", "--no-build", "--project", str(repo_root / "src" / "Bytex.Cli"), "--"] + args
    print("+", " ".join(cmd), flush=True)
    subprocess.run(cmd, cwd=repo_root, check=True)


def main() -> int:
    parser = argparse.ArgumentParser(description="Download Binance Vision BTCUSDT 15m data and build BYTEX catalogs.")
    parser.add_argument("--work-dir", default="work/vpin-kelly-guard", help="Working directory (relative to repository root) for raw ZIPs, CSVs, and Parquet catalogs.")
    parser.add_argument("--dotnet", default="dotnet", help="Path to dotnet executable.")
    parser.add_argument("--skip-catalog", action="store_true", help="Only download, verify, and build CSVs.")
    args = parser.parse_args()

    strategy_dir = Path(__file__).resolve().parent.parent
    repo_root = strategy_dir.parent.parent.parent
    work_dir = Path(args.work_dir)
    if not work_dir.is_absolute():
        work_dir = repo_root / work_dir

    raw_dir = work_dir / "raw"
    csv_dir = work_dir / "csv"
    instrument_json = strategy_dir / "data" / "btcusdt-spot.json"
    checksums_out = strategy_dir / "data" / "SHA256SUMS.txt"

    checksum_rows: list[str] = []
    split_csvs: dict[str, Path] = {}

    for split_name, months in SPLITS.items():
        print(f"=== Preparing split {split_name} ({len(months)} months) ===", flush=True)
        out_csv, count, median_daily = prepare_split(split_name, months, raw_dir, csv_dir, checksum_rows)
        split_csvs[split_name] = out_csv
        print(f"Split {split_name}: {count:,} bars -> {out_csv}", flush=True)
        if median_daily is not None:
            bucket_vol = round(median_daily / 24.0)
            print(f"2024 In-Sample median daily BTC volume: {median_daily:,.2f} BTC -> suggested VpinBucketVolume (daily/24) = {bucket_vol} BTC", flush=True)

    checksums_out.write_text("\n".join(checksum_rows) + "\n", encoding="utf-8")
    print(f"Wrote verified SHA-256 manifest: {checksums_out}", flush=True)

    if args.skip_catalog:
        return 0

    for split_name, csv_path in split_csvs.items():
        cat_path = work_dir / f"catalog-{split_name}"
        if cat_path.exists():
            import shutil
            shutil.rmtree(cat_path)
        run_cli(repo_root, args.dotnet, [
            "catalog", "add-instrument",
            "--path", str(cat_path),
            "--file", str(instrument_json),
        ])
        run_cli(repo_root, args.dotnet, [
            "catalog", "import-csv",
            "--path", str(cat_path),
            "--file", str(csv_path),
            "--kind", "bars",
            "--instrument", "bx-market:v2/BINANCE/BTCUSDT",
            "--candle-series", "bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider",
            "--timestamp-format", "unix_ms",
        ])
        run_cli(repo_root, args.dotnet, ["catalog", "check", "--path", str(cat_path)])
        run_cli(repo_root, args.dotnet, ["catalog", "info", "--path", str(cat_path)])

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
