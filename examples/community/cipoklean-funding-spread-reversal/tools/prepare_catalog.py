#!/usr/bin/env python3
"""Download the verified Binance Vision data and build the local Bytex catalog."""

import argparse
import shutil
import subprocess
import sys
from pathlib import Path

SCRIPT_DIR = Path(__file__).resolve().parent
STRATEGY_DIR = SCRIPT_DIR.parent
REPO_ROOT = STRATEGY_DIR.parents[2]
REL_STRATEGY = STRATEGY_DIR.relative_to(REPO_ROOT)

BTC_MARKET = "bx-market:v2/BINANCE/BTCUSDT-PERP"
ETH_MARKET = "bx-market:v2/BINANCE/ETHUSDT-PERP"
BTC_CANDLES = "bx-candle:v2/BINANCE/BTCUSDT-PERP/hour/4/last/provider"
ETH_CANDLES = "bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/4/last/provider"


def run(command: list[str]) -> None:
    print("+ " + " ".join(command), flush=True)
    subprocess.run(command, cwd=REPO_ROOT, check=True)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--start-month", default="2024-01")
    parser.add_argument("--end-month", default="2026-11")
    parser.add_argument("--skip-download", action="store_true", help="use the CSVs already under data/ without downloading them again")
    parser.add_argument("--replace", action="store_true", help="remove an existing generated catalog before rebuilding it")
    args = parser.parse_args()

    dotnet = shutil.which("dotnet")
    if dotnet is None:
        raise RuntimeError("dotnet is not on PATH")

    catalog = STRATEGY_DIR / "catalog"
    if catalog.exists():
        if not args.replace:
            raise RuntimeError(f"{catalog} already exists; remove it or rerun with --replace")
        shutil.rmtree(catalog)

    downloader = SCRIPT_DIR / "download_binance_vision.py"
    datasets = {
        "btcusdt": ("BTCUSDT", BTC_MARKET, BTC_CANDLES),
        "ethusdt": ("ETHUSDT", ETH_MARKET, ETH_CANDLES),
    }

    for directory, (symbol, _, _) in datasets.items():
        out = STRATEGY_DIR / "data" / directory
        if not args.skip_download:
            run([
                sys.executable,
                str(downloader),
                "--symbol",
                symbol,
                "--out",
                str(out),
                "--start-month",
                args.start_month,
                "--end-month",
                args.end_month,
            ])
        elif not (out / f"{directory}-perp-4h-close-stamped.csv").exists():
            raise RuntimeError(f"--skip-download was given but {out} is incomplete")

    cli = [dotnet, "run", "--project", "src/Bytex.Cli", "--"]
    for instrument in sorted(STRATEGY_DIR.glob("instrument.*.instrument")):
        run(cli + ["catalog", "add-instrument", "-p", str(catalog), "-f", str(instrument)])

    for directory, (_, market, candles) in datasets.items():
        bars = STRATEGY_DIR / "data" / directory / f"{directory}-perp-4h-close-stamped.csv"
        funding = STRATEGY_DIR / "data" / directory / f"{directory}-perp-funding.csv"
        run(cli + [
            "catalog",
            "import-csv",
            "-p",
            str(catalog),
            "-f",
            str(bars),
            "-k",
            "bars",
            "-i",
            market,
            "--candle-series",
            candles,
        ])
        run([
            dotnet,
            "run",
            "--project",
            str(SCRIPT_DIR / "ImportFunding.csproj"),
            "--",
            str(catalog),
            str(funding),
            market,
        ])

    run(cli + ["catalog", "check", "-p", str(catalog)])
    run(cli + ["catalog", "info", "-p", str(catalog)])
    print(f"Catalog ready at {catalog}")
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except Exception as exc:
        print(f"prepare catalog failed: {exc}", file=sys.stderr)
        raise SystemExit(1)
