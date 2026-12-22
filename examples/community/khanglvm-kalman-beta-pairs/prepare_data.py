#!/usr/bin/env python3
"""Download 12 months of public Binance UM Futures 4h bars from data.binance.vision
and populate a deterministic local SIM catalog for khanglvm-kalman-beta-pairs.
"""
from __future__ import annotations

import csv
import hashlib
import io
import json
import shutil
import subprocess
import sys
import tempfile
import urllib.request
import zipfile
from pathlib import Path

BAR_DURATION_MS = 4 * 60 * 60 * 1000

EXPECTED_SHA256: dict[str, str] = {
    "ETHUSDT": "a71a69798a2eea27026926e0a592dbe75e0097cad0313c2c0fdb6e3c1c00822c",
    "BTCUSDT": "eae7d162d4509a84487eb3f3a9914ede2902bfb315c5737a9714e7d8a1ca12e7",
}

MONTHS = [
    "2025-12", "2026-01", "2026-02", "2026-03", "2026-04", "2026-05",
    "2026-06", "2026-07", "2026-08", "2026-09", "2026-10", "2026-11",
]

INSTRUMENTS = [
    {
        "kind": "CryptoPerpetual",
        "id": "bx-market:v2/SIM/ETHUSDT-PERP",
        "rawSymbol": "ETHUSDT",
        "assetClass": "crypto",
        "instrumentClass": "swap",
        "baseCurrency": "ETH",
        "quoteCurrency": "USDT",
        "settlementCurrency": "USDT",
        "isInverse": False,
        "pricePrecision": 2,
        "sizePrecision": 3,
        "priceIncrement": "0.01",
        "sizeIncrement": "0.001",
        "multiplier": "1",
        "lotSize": "0.001",
        "minQuantity": "0.001",
        "minNotional": "20 USDT",
        "marginInit": 0.1,
        "marginMaint": 0.05,
        "marginSource": "unrecorded",
        "maxLeverage": 10,
        "makerFee": 0.0002,
        "takerFee": 0.0005,
        "eventTime": 0,
        "createdTime": 0,
    },
    {
        "kind": "CryptoPerpetual",
        "id": "bx-market:v2/SIM/BTCUSDT-PERP",
        "rawSymbol": "BTCUSDT",
        "assetClass": "crypto",
        "instrumentClass": "swap",
        "baseCurrency": "BTC",
        "quoteCurrency": "USDT",
        "settlementCurrency": "USDT",
        "isInverse": False,
        "pricePrecision": 2,
        "sizePrecision": 3,
        "priceIncrement": "0.01",
        "sizeIncrement": "0.001",
        "multiplier": "1",
        "lotSize": "0.001",
        "minQuantity": "0.001",
        "minNotional": "20 USDT",
        "marginInit": 0.1,
        "marginMaint": 0.05,
        "marginSource": "unrecorded",
        "maxLeverage": 10,
        "makerFee": 0.0002,
        "takerFee": 0.0005,
        "eventTime": 0,
        "createdTime": 0,
    },
]


def download_symbol_csv(symbol: str, out_csv: Path) -> tuple[int, str]:
    rows: list[list[str]] = []
    for ym in MONTHS:
        url = f"https://data.binance.vision/data/futures/um/monthly/klines/{symbol}/4h/{symbol}-4h-{ym}.zip"
        req = urllib.request.Request(url, headers={"User-Agent": "bytex-community-prepare/1.0"})
        with urllib.request.urlopen(req, timeout=30) as resp:
            payload = resp.read()
        with zipfile.ZipFile(io.BytesIO(payload)) as zf:
            name = zf.namelist()[0]
            with zf.open(name) as raw:
                reader = csv.reader(io.TextIOWrapper(raw, encoding="utf-8"))
                for row in reader:
                    if not row or not row[0].isdigit():
                        continue
                    close_ts_ms = str(int(row[0]) + BAR_DURATION_MS)
                    rows.append([close_ts_ms, row[1], row[2], row[3], row[4], row[5]])

    rows.sort(key=lambda r: int(r[0]))
    with out_csv.open("w", encoding="utf-8", newline="") as handle:
        writer = csv.writer(handle)
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        writer.writerows(rows)

    digest = hashlib.sha256(out_csv.read_bytes()).hexdigest()
    return len(rows), digest


def run_cli(args: list[str]) -> None:
    cmd = ["dotnet", "run", "--project", "src/Bytex.Cli", "--", *args]
    subprocess.run(cmd, check=True)


def main() -> int:
    clean = "--clean" in sys.argv[1:]
    positional = [arg for arg in sys.argv[1:] if arg != "--clean"]
    catalog_path = Path(positional[0]) if positional else Path("./catalog-kalman")

    if catalog_path.exists() and any(catalog_path.iterdir()):
        if not clean:
            print(
                f"Refusing to import into non-empty catalog {catalog_path}. "
                "Remove it first or pass --clean to avoid duplicating bars.",
                file=sys.stderr,
            )
            return 1
        shutil.rmtree(catalog_path)

    catalog_path.mkdir(parents=True, exist_ok=True)
    catalog_arg = str(catalog_path)

    with tempfile.TemporaryDirectory(prefix="kalman-data-") as tmp_dir:
        tmp = Path(tmp_dir)
        for spec in INSTRUMENTS:
            inst_file = tmp / f"{spec['rawSymbol'].lower()}.json"
            inst_file.write_text(json.dumps(spec, indent=2), encoding="utf-8")
            run_cli(["catalog", "add-instrument", "--path", catalog_arg, "--file", str(inst_file)])

        for symbol, market_id, series_id in [
            ("ETHUSDT", "bx-market:v2/SIM/ETHUSDT-PERP", "bx-candle:v2/SIM/ETHUSDT-PERP/hour/4/last/provider"),
            ("BTCUSDT", "bx-market:v2/SIM/BTCUSDT-PERP", "bx-candle:v2/SIM/BTCUSDT-PERP/hour/4/last/provider"),
        ]:
            csv_path = tmp / f"{symbol.lower()}_4h_202512_202611.csv"
            count, digest = download_symbol_csv(symbol, csv_path)
            print(f"{symbol}: {count} rows, sha256={digest}")
            expected = EXPECTED_SHA256.get(symbol)
            if expected and digest != expected:
                print(
                    f"Checksum mismatch for {symbol}: expected {expected}, got {digest}",
                    file=sys.stderr,
                )
                return 2
            run_cli([
                "catalog", "import-csv",
                "--path", catalog_arg,
                "--file", str(csv_path),
                "--kind", "bars",
                "--instrument", market_id,
                "--candle-series", series_id,
                "--timestamp-format", "unix_ms",
            ])

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
