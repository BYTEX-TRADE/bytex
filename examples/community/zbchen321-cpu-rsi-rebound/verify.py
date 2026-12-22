"""Replay the same strategy against deterministic exit cases and optional archived bars."""
import argparse
import csv
import hashlib
import io
import json
from decimal import Decimal
from pathlib import Path
import subprocess
import tempfile
from urllib.request import urlopen
import zipfile


ENTRY = Path(__file__).resolve().parent
MARKET = "bx-market:v2/SIM/BTCUSDT"
SERIES = "bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider"
MINUTE_MS = 60_000
MINUTE_NS = MINUTE_MS * 1_000_000
SOURCE = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1m"
ARCHIVES = {
    "2025-01": "8d028b2f91aad57d6b693d44449c93f9c4b7044f55f298c8a3ac40ab676dafac",
    "2025-07": "3377e023fe252418cfaf46c9e23b3f0d1e56fb2fd89b4191fc66262b947a0ee2",
}


def dotnet(project, *args):
    subprocess.run(["dotnet", "run", "--no-build", "--project", project, "--",
                    *map(str, args)], check=True)


def cli(*args):
    dotnet("src/Bytex.Cli", *args)


def fixture(case):
    # Establish oversold RSI with 20 down bars, then use one small up bar.
    first_close = 1_735_689_660_000
    opening = 50_000
    changes = [100] * 20 if case == "no-signal" else [-50] * 20 + [20]
    changes += {"stop": [-400], "target": [700], "timeout": [],
                "no-signal": []}[case] + [0] * 32
    for index, change in enumerate(changes):
        close = opening + change
        yield (first_close + index * MINUTE_MS, opening,
               max(opening, close) + 1, min(opening, close) - 1, close, "10")
        opening = close


def archived_rows(month):
    basename = f"BTCUSDT-1m-{month}"
    with urlopen(f"{SOURCE}/{basename}.zip", timeout=45) as response:
        data = response.read()
    if hashlib.sha256(data).hexdigest() != ARCHIVES[month]:
        raise ValueError(f"{basename}: archive checksum changed")
    with zipfile.ZipFile(io.BytesIO(data)) as archive:
        with archive.open(f"{basename}.csv") as stream:
            previous = None
            for row in csv.reader(io.TextIOWrapper(stream, encoding="utf-8")):
                open_us = int(row[0])
                if open_us % (MINUTE_MS * 1000) or (previous is not None
                        and open_us != previous + MINUTE_MS * 1000):
                    raise ValueError(f"{basename}: unexpected open time {open_us}")
                previous = open_us
                yield (open_us // 1000 + MINUTE_MS, *row[1:6])


def replay(root, name, instrument, rows):
    folder = root / name
    folder.mkdir()
    candles = folder / "bars.csv"
    with candles.open("w", newline="", encoding="utf-8") as stream:
        writer = csv.writer(stream)
        writer.writerow(("timestamp", "open", "high", "low", "close", "volume"))
        writer.writerows(rows)
    catalog = folder / "catalog"
    cli("catalog", "add-instrument", "--path", catalog, "--file", instrument)
    cli("catalog", "import-csv", "--path", catalog, "--file", candles, "--kind",
        "bars", "--instrument", MARKET, "--candle-series", SERIES,
        "--timestamp-format", "unix_ms")
    config = json.loads((ENTRY / "backtest.json").read_text(encoding="utf-8"))
    config["engine"]["runId"] = name
    config["data"][0]["catalogPath"] = str(catalog)
    config_file = folder / "backtest.json"
    config_file.write_text(json.dumps(config, indent=2) + "\n", encoding="utf-8")
    reports = folder / "reports"
    cli("backtest", "--config", config_file, "--output", reports)
    result_file = reports / name / "result.json"
    return json.loads(result_file.read_text(encoding="utf-8"), parse_float=Decimal)


def verify_fixture(case, result):
    fills = result["fills"]
    if case == "no-signal":
        assert not fills and not result["orders"], case
        return
    entry, exit_fill = fills
    assert [entry["side"], exit_fill["side"]] == ["buy", "sell"], case
    assert all(Decimal(fill["lastQty"]) == Decimal("0.02") for fill in fills), case
    expected = {"stop": "stopMarket", "target": "limit", "timeout": "market"}[case]
    orders = {order["clientOrderId"]: order for order in result["orders"]}
    assert orders[exit_fill["clientOrderId"]]["type"] == expected, case
    assert len(result["positions"]) == 1 and result["positions"][0]["side"] == "flat", case
    assert all(order["status"] in {"filled", "canceled"} for order in orders.values()), case
    assert len([order for order in orders.values() if order["side"] == "buy"]) == 1, case
    expected_cancellations = {"stop": {"limit"}, "target": {"stopMarket"},
                 "timeout": {"stopMarket", "limit"}}[case]
    assert {order["type"] for order in orders.values()
            if order["status"] == "canceled"} == expected_cancellations, case
    elapsed_bars = 30 if case == "timeout" else 1
    assert exit_fill["eventTime"] - entry["eventTime"] == elapsed_bars * MINUTE_NS, case


def verify_exposure(result):
    assert not result["faultedStrategies"], result["runId"]
    balance = Decimal(0)
    for fill in result["fills"]:
        quantity = Decimal(fill["lastQty"])
        balance += quantity if fill["side"] == "buy" else -quantity
        assert Decimal(0) <= balance <= Decimal("0.02"), (result["runId"], fill)


def summarize(result):
    usd = next(item for item in result["currencies"] if item["currency"] == "USDT")
    types = {order["clientOrderId"]: order["type"] for order in result["orders"]}
    exits = {}
    for fill in (fill for fill in result["fills"] if fill["side"] == "sell"):
        order_type = types[fill["clientOrderId"]]
        exits[order_type] = exits.get(order_type, 0) + 1
    return {
        "bars": result["iterations"], "fills": len(result["fills"]), "sellFillsByOrderType": exits,
        "endingUsdt": str(usd["endingBalance"]), "netPnlUsdt": str(usd["totalPnl"]),
        "maxDrawdownUsdt": str(usd["maxDrawdown"]), "feesUsdt": str(usd["totalCommissions"]),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--historical", action="store_true",
                        help="also fetch and replay two checksum-pinned Binance spot archives")
    parser.add_argument("--output", type=Path, default=Path("reports-rsi-verification"))
    args = parser.parse_args()
    if not __debug__:
        parser.error("run with Python assertions enabled")
    if not Path("Bytex.slnx").is_file():
        parser.error("run from the BYTEX repository root after dotnet build")
    args.output.mkdir(parents=True, exist_ok=True)
    root = Path(tempfile.mkdtemp(prefix="rsi-", dir=args.output.resolve()))
    seed_catalog = root / "instrument-source"
    dotnet("examples/Bytex.Examples", "write-sample-catalog", seed_catalog, 1)
    instrument, = seed_catalog.rglob("bx-market%3Av2%2FSIM%2FBTCUSDT.json")
    summary = {}
    for case in ("stop", "target", "timeout", "no-signal"):
        result = replay(root, case, instrument, fixture(case))
        verify_fixture(case, result)
        verify_exposure(result)
        summary[case] = summarize(result) if result["currencies"] else {"fills": 0}
    if args.historical:
        for month in ARCHIVES:
            result = replay(root, month, instrument, archived_rows(month))
            verify_exposure(result)
            summary[month] = summarize(result)
    output = root / "verification.json"
    output.write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print(output)


if __name__ == "__main__":
    main()
