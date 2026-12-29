"""Prices, backtests and the study behind Expiry Friday. Python 3.10+, standard library only.

Run from the repository root, after building the CLI and the strategy in Release:

    python3 <entry>/tool/study.py data            BTC prices only: enough for the submitted run
    python3 <entry>/tool/study.py data --all      all seven coins
    python3 <entry>/tool/study.py runs            every backtest of the study
    python3 <entry>/tool/study.py report          the tables, the pass marks and the chart
"""
import argparse
import csv
import hashlib
import io
import json
import os
import shutil
import subprocess
import sys
import urllib.request
import zipfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

ENTRY = Path(__file__).resolve().parent.parent
WORK = Path("data/expiry-friday")
CLI = "src/Bytex.Cli/bin/Release/net10.0/bytex.dll"
PLUGINS = ENTRY / "strategy/bin/Release/net10.0"
HOUR_MS = 3_600_000
# Price decimals, size decimals: fine enough for every price since 2018.
COINS = {"BTC": (2, 5), "ETH": (2, 5), "BNB": (4, 4), "XRP": (5, 1), "LTC": (2, 4), "ADA": (5, 1), "TRX": (5, 1)}
UNSEEN = ["BNB", "XRP", "LTC", "ADA", "TRX"]
MONTHS = [f"{y}-{m:02d}" for y in range(2018, 2027) for m in range(1, 13) if "2018-09" <= f"{y}-{m:02d}" <= "2026-11"]
SHIFTS = range(28)


def fetch(base, coin, month):
    """One monthly archive, checked against the checksum the archive publishes."""
    name = f"{coin}USDT-1h-{month}.zip"
    path = WORK / "archive" / name
    url = f"{base}/data/spot/monthly/klines/{coin}USDT/1h/{name}"
    if not path.exists():
        path.write_bytes(urllib.request.urlopen(url, timeout=60).read())
    want = urllib.request.urlopen(url + ".CHECKSUM", timeout=60).read().decode().split()[0]
    got = hashlib.sha256(path.read_bytes()).hexdigest()
    if got != want:
        path.unlink()
        raise SystemExit(f"{name}: checksum {got} is not the published {want}")
    return name, got


def bytex(*args):
    done = subprocess.run(["dotnet", CLI, *map(str, args)], capture_output=True, text=True)
    if done.returncode:
        raise SystemExit(f"bytex {' '.join(map(str, args))}\n{done.stdout[-3000:]}{done.stderr[-3000:]}")
    return done.stdout


def data(base, coins):
    (WORK / "archive").mkdir(parents=True, exist_ok=True)
    for coin in coins:
        with ThreadPoolExecutor(8) as pool:
            sums = list(pool.map(lambda m: fetch(base, coin, m), MONTHS))
        rows, last = [], 0
        for name, _ in sums:
            with zipfile.ZipFile(WORK / "archive" / name) as z:
                for r in csv.reader(io.TextIOWrapper(z.open(z.namelist()[0]), "utf-8")):
                    if not r[0].isdigit():
                        continue
                    # Archives from 2025 on are stamped in microseconds.
                    t = int(r[0]) // 1000 if len(r[0]) > 13 else int(r[0])
                    if t <= last or t % HOUR_MS:
                        raise SystemExit(f"{name}: candle {t} is out of order or off the hour")
                    last = t
                    # The engine is given a candle when it ends, never before.
                    rows.append((t + HOUR_MS, *r[1:6]))
        bars = WORK / f"{coin}.csv"
        with bars.open("w", newline="") as f:
            csv.writer(f).writerows([("timestamp", "open", "high", "low", "close", "volume"), *rows])
        catalog, key = WORK / "catalog" / coin, f"bx-market:v2/BINANCE/{coin}USDT"
        if catalog.exists():
            print(f"{coin}: {catalog} exists, not imported again. Delete it to start over.")
            continue
        price, size = COINS[coin]
        definition = WORK / f"{coin}.json"
        definition.write_text(json.dumps({
            "kind": "CurrencyPair", "id": key, "rawSymbol": f"{coin}USDT", "assetClass": "crypto", "instrumentClass": "spot",
            "quoteCurrency": "USDT", "baseCurrency": coin, "pricePrecision": price, "sizePrecision": size,
            "priceIncrement": f"{10 ** -price:.{price}f}", "sizeIncrement": f"{10 ** -size:.{size}f}",
            "makerFee": 0.001, "takerFee": 0.001, "eventTime": 0, "createdTime": 0}))
        bytex("catalog", "add-instrument", "--path", catalog, "--file", definition)
        bytex("catalog", "import-csv", "--path", catalog, "--file", bars, "--kind", "bars", "--instrument", key,
              "--candle-series", f"bx-candle:v2/BINANCE/{coin}USDT/hour/1/last/provider", "--timestamp-format", "unix_ms")
        bytex("catalog", "check", "--path", catalog)
        digest = hashlib.sha256("".join(s for _, s in sums).encode()).hexdigest()
        print(f"{coin}: {len(rows)} hourly candles, {len(sums)} archives, digest {digest}")


def config(coin="BTC", hours=48, shift=0, trend=100, start="2019-01-01T00:00:00Z", end=None, run="expiry-friday"):
    key, series = f"bx-market:v2/BINANCE/{coin}USDT", f"bx-candle:v2/BINANCE/{coin}USDT/hour/1/last/provider"
    feed = {"catalogPath": f"./{WORK}/catalog/{coin}", "dataKind": "bars", "candleSeries": series}
    if end:
        feed["end"] = end
    return {
        "engine": {"runId": run, "tradingRuntime": {"moduleHostId": "BACKTESTER-001"}},
        "venues": [{"venue": "BINANCE", "accountType": "cash", "startingBalances": ["10000 USDT"]}],
        "data": [feed],
        "strategies": [{"providerId": "bytex.importable", "name": "Bytex.Community.ExpiryFriday.ExpiryFridayStrategy", "payload": {
            "strategyId": "ExpiryFriday-001", "marketKey": key, "candleSeries": series, "trendDays": trend,
            "hoursBefore": hours, "shiftDays": shift, "exposure": 0.95, "tradeFrom": start}}],
        "outputDirectory": "./reports"}


def plan():
    todo = {}
    def add(name, **k):
        todo[name] = config(run=name, **k)
    for coin in COINS:
        add(f"{coin}-plain", coin=coin, hours=0)
        for s in SHIFTS:
            add(f"{coin}-shift{s:02d}", coin=coin, shift=s)
    for coin in ("BTC", "ETH"):
        for half, k in (("early", {"end": "2023-01-01T00:00:00Z"}), ("late", {"start": "2023-01-01T00:00:00Z"})):
            add(f"{coin}-{half}-plain", coin=coin, hours=0, **k)
            add(f"{coin}-{half}-shift00", coin=coin, **k)
    for label, k in (("trend50", {"trend": 50}), ("trend200", {"trend": 200})):
        add(f"BTC-{label}-plain", hours=0, **k)
        add(f"BTC-{label}-shift00", **k)
    add("BTC-24h-shift00", hours=24)
    add("BTC-72h-shift00", hours=72)
    # Added after the results were known, and labelled so in the README: do the unseen coins hold up in both halves?
    for coin in UNSEEN:
        for half, k in (("early", {"end": "2023-01-01T00:00:00Z"}), ("late", {"start": "2023-01-01T00:00:00Z"})):
            add(f"{coin}-{half}-plain", coin=coin, hours=0, **k)
            add(f"{coin}-{half}-shift00", coin=coin, **k)
    return todo


def one(item):
    """One backtest. Its report is about 10 MB, so only the figures the study needs are kept."""
    name, settings = item
    path, reports = WORK / "configs" / f"{name}.json", WORK / "reports"
    path.write_text(json.dumps(settings))
    bytex("--plugins", PLUGINS, "backtest", "--config", path, "--output", reports)
    result = json.loads((reports / name / "result.json").read_text())
    if result["faultedStrategies"]:
        raise SystemExit(f"{name}: the strategy faulted")
    usdt = next(c for c in result["currencies"] if c["currency"] == "USDT")
    shutil.rmtree(reports / name)
    return [name, usdt["endingBalance"], usdt["maxDrawdownPercent"], usdt["sharpeRatio"], usdt["totalCommissions"], result["totalOrders"],
            result["totalPositions"], result["participation"]["boundedFills"]]


def runs():
    todo = plan()
    for folder in ("configs", "reports"):
        (WORK / folder).mkdir(parents=True, exist_ok=True)
    out = ENTRY / "evidence/runs.csv"
    out.parent.mkdir(exist_ok=True)
    # Delete runs.csv to redo everything; otherwise only what is missing from it is run.
    done = {r[0]: r for r in list(csv.reader(out.open()))[1:]} if out.exists() else {}
    with ThreadPoolExecutor(os.cpu_count() or 1) as pool:
        done |= {r[0]: r for r in pool.map(one, [i for i in todo.items() if i[0] not in done])}
    rows = [done[name] for name in todo]
    with out.open("w", newline="") as f:
        csv.writer(f, lineterminator="\n").writerows(
            [("run", "ending_usdt", "max_drawdown_pct", "sharpe", "fees_usdt", "orders", "positions", "volume_limited_fills"), *rows])
    print(f"{len(rows)} runs in {out}")


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("step", choices=["data", "runs", "report"])
    p.add_argument("--all", action="store_true")
    p.add_argument("--base", default="https://data.binance.vision")
    a = p.parse_args()
    if a.step == "data":
        data(a.base.rstrip("/"), COINS if a.all else ["BTC"])
    elif a.step == "runs":
        runs()
    else:
        sys.path.insert(0, str(ENTRY / "tool"))
        import report
        report.main()
