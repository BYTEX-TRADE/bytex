#!/usr/bin/env python3
"""Rebuild the data, run every backtest quoted in README.md and check result.json.

Run from the repository root with Python 3.10+ and the .NET 10 SDK:

    dotnet build src/Bytex.Cli -c Release
    dotnet build examples/community/tomiyato-half-kept -c Release
    python examples/community/tomiyato-half-kept/reproduce.py

Everything is written to ./half-kept-work. Only the standard library is used and no key is needed.
"""
import concurrent.futures
import csv
import datetime
import hashlib
import io
import json
import math
import pathlib
import subprocess
import sys
import urllib.request
import zipfile

HERE = pathlib.Path(__file__).resolve().parent
WORK = pathlib.Path("half-kept-work")
PLUGIN = HERE / "bin/Release/net10.0"
CLI = pathlib.Path("src/Bytex.Cli/bin/Release/net10.0/bytex.dll")
ARCHIVE = "https://data.binance.vision/data/spot/monthly/klines"
HOUR = 3_600_000


def months(symbol):
    first = (2019, 1) if symbol in ("BTCUSDT", "ETHUSDT") else (2020, 9)
    return [f"{y}-{m:02d}" for y in range(2019, 2027) for m in range(1, 13) if first <= (y, m) <= (2026, 11)]


# The merged CSV files these results were computed from.
CSV_SHA256 = {
    "BTCUSDT": "77de9cf0c8420ebb1f935f1e0a7aad99e471a55d329e2ef9f9ff49ef2848f286",
    "ETHUSDT": "fc4cb01a083e820e0ecf5e5be6906251cfd7bb303efc0a8f9aa946811209458f",
    "BNBUSDT": "d770acac0cf42c6abe95e380fc32ca170d8ef5c0152605a5d59a0fb8270cfcaf",
    "XRPUSDT": "d49529b8fa26e725e742f5400403ba2b62f98553dd453380c22fb3468b8581a1",
    "LTCUSDT": "bce692743b2c431c09d4912a24aa80c00af02e6d184218a224320cfac7987020",
    "ADAUSDT": "5e07a35c6b33e6158d74e9686a10aa48b18ae56b730ebfb3bd33d1564ac65442",
    "LINKUSDT": "d8699fe99169e6dae8c6127bb274f258a095ee951d56ebc68e65cb3f5ed32be9",
    "SOLUSDT": "973b9b7c16ddc0666c67789200ca9290aaa89de38ed1763ab9d7a9a5dc6155c1",
}

SIX = ["BNBUSDT", "XRPUSDT", "LTCUSDT", "ADAUSDT", "LINKUSDT", "SOLUSDT"]
TEST = ("2020-10-01T00:00:00Z", "2026-12-01T00:00:00Z")
DEVELOPMENT = ("2019-01-01T00:00:00Z", "2023-01-01T00:00:00Z")
LATER = ("2023-01-01T00:00:00Z", "2026-12-01T00:00:00Z")
VOLATILE = {"runStarted", "runFinished", "elapsedSeconds"}
# These five lists are nearly all of the Engine's 19 MB file. result.json carries their SHA-256 in place of their content.
LONG_LISTS = ["accounts", "equityCurves", "orders", "fills", "positions"]
MAIN = "half-kept-six-coins"
RUNS = [
    (MAIN, SIX, TEST, {}, {}),
    *[(symbol[:-4].lower(), [symbol], TEST, {}, {}) for symbol in SIX],
    ("btc-development", ["BTCUSDT"], DEVELOPMENT, {}, {}),
    ("eth-development", ["ETHUSDT"], DEVELOPMENT, {}, {}),
    ("btc-later", ["BTCUSDT"], LATER, {}, {}),
    ("eth-later", ["ETHUSDT"], LATER, {}, {}),
    ("six-double-fee", SIX, TEST, {}, {"feeModel": {"kind": "percent", "rate": 0.002}}),
    ("six-low-first", SIX, TEST, {}, {"barExecution": "lowFirst"}),
    ("six-high-first", SIX, TEST, {}, {"barExecution": "highFirst"}),
    ("six-tick-path", SIX, TEST, {}, {"barExecution": "tickSizePath"}),
    ("six-jump-2.5", SIX, TEST, {"jump": 2.5}, {}),
    ("six-jump-3.5", SIX, TEST, {"jump": 3.5}, {}),
    ("six-wait-1", SIX, TEST, {"entryBars": 1}, {}),
    ("six-wait-12", SIX, TEST, {"entryBars": 12}, {}),
    ("six-stay-24", SIX, TEST, {"maxBars": 24}, {}),
    ("six-stay-168", SIX, TEST, {"maxBars": 168}, {}),
]


def fetch(url):
    with urllib.request.urlopen(url, timeout=60) as reply:
        return reply.read()


def month(symbol, name):
    """One monthly archive, checked against the SHA-256 that Binance publishes beside it."""
    file = f"{symbol}-1h-{name}.zip"
    path = WORK / "archive" / file
    url = f"{ARCHIVE}/{symbol}/1h/{file}"
    if not path.exists():
        data = fetch(url)
        if hashlib.sha256(data).hexdigest() != fetch(url + ".CHECKSUM").split()[0].decode():
            raise SystemExit(f"checksum mismatch: {file}")
        path.write_bytes(data)
    with zipfile.ZipFile(path) as archive:
        text = archive.read(archive.namelist()[0]).decode()
    rows = [row for row in csv.reader(io.StringIO(text)) if row and row[0].isdigit()]
    # Spot archives switched from milliseconds to microseconds in January 2025.
    return [(int(r[0]) // (1000 if len(r[0]) > 13 else 1), *r[1:6]) for r in rows]


def prepare(symbol):
    with concurrent.futures.ThreadPoolExecutor(8) as pool:
        rows = [row for part in pool.map(lambda name: month(symbol, name), months(symbol)) for row in part]
    lines = ["timestamp,open,high,low,close,volume"]
    # The Engine stamps a bar at its close; the archive stamps it at its open.
    lines += [",".join([str(opened + HOUR), *values]) for opened, *values in rows]
    path = WORK / f"{symbol}-1h.csv"
    path.write_bytes(("\n".join(lines) + "\n").encode())
    digest = hashlib.sha256(path.read_bytes()).hexdigest()
    print(f"{path}  {len(rows)} bars  sha256 {digest}")
    if digest != CSV_SHA256[symbol]:
        raise SystemExit(f"{symbol}: the archive no longer gives the file these results were computed from")
    catalog = str(WORK / "catalog")
    bytex("catalog", "add-instrument", "--path", catalog, "--file", str(HERE / f"{symbol}.instrument.json"))
    bytex("catalog", "import-csv", "--path", catalog, "--file", str(path), "--kind", "bars", "--instrument",
          f"bx-market:v2/BINANCE/{symbol}", "--candle-series", series(symbol), "--timestamp-format", "unix_ms")


def series(symbol):
    return f"bx-candle:v2/BINANCE/{symbol}/hour/1/last/provider"


def bytex(*args):
    done = subprocess.run(["dotnet", str(CLI), "--log-level", "Error", *args], capture_output=True, text=True)
    if done.returncode:
        raise SystemExit(f"bytex {' '.join(args)}\n{done.stdout}\n{done.stderr}")


def run(name, symbols, period, parameters, venue):
    config = json.loads((HERE / "backtest.json").read_text(encoding="utf-8"))
    config["engine"]["runId"] = name
    config["start"], config["end"] = period
    config["venues"][0].update(venue)
    data, strategy = config["data"][0], config["strategies"][0]
    config["data"] = [{**data, "catalogPath": str(WORK / "catalog"), "candleSeries": series(symbol)} for symbol in symbols]
    config["strategies"] = [{**strategy, "payload": {
        **strategy["payload"], "strategyId": f"HalfKept-{symbol[:-4]}", "marketKey": f"bx-market:v2/BINANCE/{symbol}",
        "candleSeries": series(symbol), **parameters}} for symbol in symbols]
    (WORK / f"{name}.json").write_text(json.dumps(config), encoding="utf-8")
    bytex("--plugins", str(PLUGIN), "backtest", "--config", str(WORK / f"{name}.json"), "--output", str(WORK / "reports"))
    return json.loads((WORK / "reports" / name / "result.json").read_text(encoding="utf-8"))


def usdt(result):
    return next(c for c in result["currencies"] if c["currency"] == "USDT")


def show(results):
    print(f"\n{'run':<20} {'end, USDT':>11} {'return':>8} {'max DD':>7} {'PF':>5} {'trades':>6} {'won':>6} {'average':>9}")
    for name, result in results.items():
        money, trades = usdt(result), result["trades"]
        print(f"{name:<20} {money['endingBalance']:>11,.2f} {money['returnPercent']:>7.2f}% {money['maxDrawdownPercent']:>6.2f}% "
              f"{money['profitFactor']:>5.2f} {trades['closedPositions']:>6} {trades['winRate']:>6.1%} {trades['averageReturn'] * 1e4:>6.1f} bp")
    by_year(results[MAIN]["positions"])


def cluster(positions):
    """Mean return per trade, with a t statistic that treats trades of the same calendar month as one observation."""
    groups = {}
    for position in positions:
        opened = datetime.datetime.fromtimestamp(position["tsOpened"] / 1e9, datetime.timezone.utc)
        groups.setdefault((opened.year, opened.month), []).append(position["realizedReturn"])
    returns = [r for group in groups.values() for r in group]
    mean = sum(returns) / len(returns)
    error = math.sqrt(sum(sum(r - mean for r in group) ** 2 for group in groups.values())) / len(returns)
    return len(returns), mean * 1e4, mean / error


def by_year(positions):
    print(f"\n{MAIN}: return per trade after fees, every trade weighted equally")
    years = {}
    for position in positions:
        years.setdefault(datetime.datetime.fromtimestamp(position["tsOpened"] / 1e9, datetime.timezone.utc).year, []).append(position)
    for label, part in [*sorted(years.items()), ("all", positions)]:
        count, mean, t = cluster(part)
        print(f"{label:<5} {count:>5} trades {mean:>7.1f} bp  t {t:>5.2f}")


def short(result):
    """The Engine's result as submitted: every field as it is, with a digest for each of the long lists."""
    kept = {key: value for key, value in result.items() if key not in LONG_LISTS}
    kept["sha256OfOmittedLists"] = {
        key: hashlib.sha256(json.dumps(result[key], sort_keys=True, separators=(",", ":")).encode()).hexdigest() for key in LONG_LISTS}
    return kept


def check(result):
    """The main run against the submitted result.json, long lists included. Only the clock readings may differ."""
    mine, submitted = short(result), json.loads((HERE / "result.json").read_text(encoding="utf-8"))
    differs = sorted(key for key in mine.keys() | submitted.keys() if key not in VOLATILE and mine.get(key) != submitted.get(key))
    print("\nresult.json: " + (f"DIFFERS in {', '.join(differs)}" if differs else "reproduced exactly"))
    return 1 if differs else 0


def main():
    if not CLI.exists():
        raise SystemExit("build the CLI first: dotnet build src/Bytex.Cli -c Release")
    if not (PLUGIN / "HalfKept.dll").exists():
        raise SystemExit("build the strategy first: dotnet build examples/community/tomiyato-half-kept -c Release")
    (WORK / "archive").mkdir(parents=True, exist_ok=True)
    for symbol in CSV_SHA256:
        prepare(symbol)
    # Each run is its own process with its own report directory, so a few can share the machine.
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        results = dict(zip([r[0] for r in RUNS], pool.map(lambda r: run(*r), RUNS)))
    show(results)
    return check(results[MAIN])


if __name__ == "__main__":
    sys.exit(main())
