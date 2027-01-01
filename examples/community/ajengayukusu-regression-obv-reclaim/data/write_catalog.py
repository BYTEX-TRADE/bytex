#!/usr/bin/env python3
"""Write the shipped OKX hourly CSV into ./catalog-okx at the repo root.

Uses only the engine CLI from this repo: catalog add-instrument for the
SIM BTCUSDT sample instrument, then catalog import-csv (which writes bars
through the MarketArchive writer) for the hourly candle series. Bar
timestamps are shifted from bar open to bar close, matching backtest.json.

Run from the repo root:
    python3 examples/community/ajengayukusu-regression-obv-reclaim/data/write_catalog.py

Set DOTNET to a specific dotnet binary if it is not on PATH.
"""

import csv
import json
import os
import subprocess
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve()
ROOT = HERE.parents[4]
CSV_PATH = HERE.parent / "okx_btcusdt_1h.csv"
CATALOG = ROOT / "catalog-okx"
DOTNET = os.environ.get("DOTNET", "dotnet")
HOUR_MS = 3_600_000

# The SIM BTCUSDT sample instrument, same definition the sample catalog
# command writes (price precision 2, size precision 6, fees 0.1 percent).
INSTRUMENT = {
    "kind": "CurrencyPair",
    "id": "bx-market:v2/SIM/BTCUSDT",
    "rawSymbol": "BTCUSDT",
    "assetClass": "crypto",
    "instrumentClass": "spot",
    "quoteCurrency": "USDT",
    "baseCurrency": "BTC",
    "settlementCurrency": "USDT",
    "isInverse": False,
    "pricePrecision": 2,
    "sizePrecision": 6,
    "priceIncrement": "0.01",
    "sizeIncrement": "0.000001",
    "multiplier": "1",
    "lotSize": "0.000001",
    "minQuantity": "0.000010",
    "marginInit": 0,
    "marginMaint": 0,
    "marginSource": "unrecorded",
    "makerFee": 0.001,
    "takerFee": 0.001,
    "eventTime": 0,
    "createdTime": 0,
}


def run_cli(*args):
    subprocess.run(
        [DOTNET, "run", "--project", "src/Bytex.Cli", "--", *args],
        cwd=ROOT,
        check=True,
    )


def main():
    with tempfile.TemporaryDirectory() as tmp:
        tmp = Path(tmp)
        instrument_path = tmp / "instrument.json"
        instrument_path.write_text(json.dumps(INSTRUMENT), encoding="utf-8")

        bars_path = tmp / "bars.csv"
        rows = 0
        with CSV_PATH.open(newline="", encoding="utf-8") as src, bars_path.open(
            "w", newline="", encoding="utf-8"
        ) as dst:
            reader = csv.DictReader(src)
            writer = csv.writer(dst)
            writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
            for row in reader:
                writer.writerow(
                    [
                        int(row["ts_ms"]) + HOUR_MS,
                        row["open"],
                        row["high"],
                        row["low"],
                        row["close"],
                        row["volume_btc"],
                    ]
                )
                rows += 1

        run_cli(
            "catalog", "add-instrument",
            "--path", str(CATALOG),
            "--file", str(instrument_path),
        )
        run_cli(
            "catalog", "import-csv",
            "--path", str(CATALOG),
            "--file", str(bars_path),
            "--kind", "bars",
            "--instrument", "bx-market:v2/SIM/BTCUSDT",
            "--candle-series", "bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider",
            "--timestamp-format", "unix_ms",
        )
    print(f"Wrote {rows} hourly bars to {CATALOG}")


if __name__ == "__main__":
    main()
