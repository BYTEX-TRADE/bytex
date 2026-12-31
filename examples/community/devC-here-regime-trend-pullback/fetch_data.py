#!/usr/bin/env python3
"""Fetch real Binance Spot BTCUSDT 4h klines and populate a local BYTEX catalog.

Usage (from repository root):
    python examples/community/devC-here-regime-trend-pullback/fetch_data.py --catalog ./data/catalog --verify-sha256

All temporary JSON/CSV artifacts are created inside the system temp directory so
no extra files are left inside examples/.
"""

from __future__ import annotations

import argparse
import csv
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
from datetime import datetime, timezone
from pathlib import Path

BINANCE_KLINES_URL = "https://api.binance.com/api/v3/klines"
DEFAULT_SYMBOL = "BTCUSDT"
DEFAULT_INTERVAL = "4h"
DEFAULT_START = "2024-01-01T00:00:00Z"
DEFAULT_END = "2026-12-20T00:00:00Z"
EXPECTED_BARS = 6504
EXPECTED_CSV_SHA256 = "ca9b9d7226433d1a676ba55bdf92ebf49154c90c4dd5085e14ae1b70ac9e6a9c"

INSTRUMENT_ID = "bx-market:v2/SIM/BTCUSDT"
CANDLE_SERIES = "bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider"

SIM_BTCUSDT_INSTRUMENT = {
    "kind": "CurrencyPair",
    "id": INSTRUMENT_ID,
    "rawSymbol": "BTCUSDT",
    "assetClass": "crypto",
    "instrumentClass": "spot",
    "quoteCurrency": "USDT",
    "baseCurrency": "BTC",
    "pricePrecision": 2,
    "sizePrecision": 5,
    "priceIncrement": "0.01",
    "sizeIncrement": "0.00001",
    "minQuantity": "0.00001",
    "minNotional": "5 USDT",
    "makerFee": 0.001,
    "takerFee": 0.001,
    "eventTime": 0,
    "createdTime": 0,
}


def parse_iso_utc_ms(value: str) -> int:
    normalized = value.strip()
    if normalized.endswith("Z"):
        normalized = normalized[:-1] + "+00:00"
    dt = datetime.fromisoformat(normalized)
    if dt.tzinfo is None:
        dt = dt.replace(tzinfo=timezone.utc)
    return int(dt.astimezone(timezone.utc).timestamp() * 1000)


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


def fetch_binance_klines(symbol: str, interval: str, start_ms: int, end_ms: int) -> list[list]:
    rows_by_open: dict[int, list] = {}
    cursor = start_ms
    # Binance endTime is inclusive on openTime, so subtract 1 ms from exclusive boundary.
    end_inclusive = end_ms - 1

    while cursor <= end_inclusive:
        params = urllib.parse.urlencode(
            {
                "symbol": symbol,
                "interval": interval,
                "startTime": cursor,
                "endTime": end_inclusive,
                "limit": 1000,
            }
        )
        url = f"{BINANCE_KLINES_URL}?{params}"
        payload = None
        last_err: Exception | None = None
        for attempt in range(4):
            try:
                req = urllib.request.Request(url, headers={"User-Agent": "bytex-community-fetch/1.0"})
                with urllib.request.urlopen(req, timeout=30) as resp:
                    payload = json.loads(resp.read().decode("utf-8"))
                break
            except (urllib.error.URLError, TimeoutError, json.JSONDecodeError) as exc:
                last_err = exc
                time.sleep(1.0 * (attempt + 1))

        if payload is None:
            raise RuntimeError(f"Failed fetching Binance klines at startTime={cursor}: {last_err}")

        if not payload:
            break

        for k in payload:
            open_ms = int(k[0])
            if start_ms <= open_ms < end_ms:
                rows_by_open[open_ms] = k

        last_open = int(payload[-1][0])
        if last_open < cursor:
            break
        cursor = last_open + 1
        if len(payload) < 1000:
            break

    return [rows_by_open[ts] for ts in sorted(rows_by_open)]


def write_klines_csv(klines: list[list], csv_path: Path) -> None:
    csv_path.parent.mkdir(parents=True, exist_ok=True)
    with csv_path.open("w", newline="", encoding="utf-8") as f:
        writer = csv.writer(f, lineterminator="\r\n")
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for k in klines:
            ts = datetime.fromtimestamp(int(k[0]) / 1000.0, tz=timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
            writer.writerow(
                [
                    ts,
                    float(k[1]),
                    float(k[2]),
                    float(k[3]),
                    float(k[4]),
                    float(k[5]),
                ]
            )


def resolve_bytex_command(explicit: str | None) -> list[str]:
    if explicit:
        return explicit.split()
    installed = shutil.which("bytex")
    if installed:
        return [installed]
    cli_proj = Path("src/Bytex.Cli/Bytex.Cli.csproj")
    if cli_proj.exists():
        return ["dotnet", "run", "--project", str(cli_proj), "--"]
    raise RuntimeError(
        "Could not find 'bytex' on PATH or 'src/Bytex.Cli/Bytex.Cli.csproj' in the working directory."
    )


def run_cli(base_cmd: list[str], args: list[str]) -> None:
    cmd = [*base_cmd, *args]
    print("Running:", " ".join(cmd))
    subprocess.run(cmd, check=True)


def main() -> int:
    parser = argparse.ArgumentParser(description="Fetch BTCUSDT 4h data from Binance Spot and populate a BYTEX catalog.")
    parser.add_argument("--catalog", default="./data/catalog", help="Target BYTEX catalog directory (default: ./data/catalog)")
    parser.add_argument("--start", default=DEFAULT_START, help=f"UTC start timestamp inclusive (default: {DEFAULT_START})")
    parser.add_argument("--end", default=DEFAULT_END, help=f"UTC end timestamp exclusive (default: {DEFAULT_END})")
    parser.add_argument("--csv-out", default=None, help="Optional path to save the fetched CSV (default: temporary file)")
    parser.add_argument("--csv-in", default=None, help="Optional local CSV path to import instead of downloading")
    parser.add_argument(
        "--verify-sha256",
        action="store_true",
        help=f"Verify that the CSV matches the expected SHA-256 ({EXPECTED_CSV_SHA256})",
    )
    parser.add_argument("--skip-import", action="store_true", help="Only fetch and verify CSV; do not call bytex catalog commands")
    parser.add_argument("--bytex-cmd", default=None, help="Override bytex CLI command (e.g. 'bytex' or 'dotnet run --project src/Bytex.Cli --')")
    args = parser.parse_args()

    start_ms = parse_iso_utc_ms(args.start)
    end_ms = parse_iso_utc_ms(args.end)
    if end_ms <= start_ms:
        raise ValueError("--end must be after --start")

    with tempfile.TemporaryDirectory(prefix="bytex_strategy_fetch_") as tmp_dir:
        tmp_path = Path(tmp_dir)
        csv_path = Path(args.csv_out) if args.csv_out else (tmp_path / "btcusdt_4h_20240101_20261220.csv")

        if args.csv_in:
            src_csv = Path(args.csv_in)
            if not src_csv.is_file():
                raise FileNotFoundError(f"Input CSV not found: {src_csv}")
            if args.csv_out:
                csv_path.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(src_csv, csv_path)
            else:
                csv_path = src_csv
            print(f"Using local CSV: {csv_path}")
        else:
            print(f"Fetching {DEFAULT_SYMBOL} {DEFAULT_INTERVAL} klines from {args.start} to {args.end} ...")
            klines = fetch_binance_klines(DEFAULT_SYMBOL, DEFAULT_INTERVAL, start_ms, end_ms)
            write_klines_csv(klines, csv_path)
            print(f"Wrote {len(klines)} bars to {csv_path}")

        actual_sha = sha256_file(csv_path)
        print(f"CSV SHA-256: {actual_sha}")

        if args.verify_sha256:
            if actual_sha != EXPECTED_CSV_SHA256:
                raise RuntimeError(
                    f"SHA-256 mismatch!\n  expected: {EXPECTED_CSV_SHA256}\n  actual:   {actual_sha}"
                )
            print(f"SHA-256 verified ({EXPECTED_BARS} bars).")

        if args.skip_import:
            return 0

        catalog_path = Path(args.catalog)
        if "examples" in catalog_path.resolve().parts:
            raise RuntimeError(
                f"Refusing to write catalog inside examples/ ({catalog_path}); ShippedExampleTests scans all JSON files under examples/."
            )

        instrument_json = tmp_path / "btcusdt.json"
        instrument_json.write_text(json.dumps(SIM_BTCUSDT_INSTRUMENT, indent=2), encoding="utf-8")

        base_cmd = resolve_bytex_command(args.bytex_cmd)
        run_cli(base_cmd, ["catalog", "add-instrument", "--path", str(catalog_path), "--file", str(instrument_json)])
        run_cli(
            base_cmd,
            [
                "catalog",
                "import-csv",
                "--path",
                str(catalog_path),
                "--file",
                str(csv_path),
                "--kind",
                "bars",
                "--instrument",
                INSTRUMENT_ID,
                "--candle-series",
                CANDLE_SERIES,
                "--timestamp-format",
                "iso",
            ],
        )
        run_cli(base_cmd, ["catalog", "info", "--path", str(catalog_path)])

    return 0


if __name__ == "__main__":
    sys.exit(main())
