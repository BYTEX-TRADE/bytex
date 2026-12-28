#!/usr/bin/env python3
"""Rebuild the data, run every backtest quoted in README.md and check result.json.

Run from the repository root with Python 3.10+ and the .NET 10 SDK:

    dotnet build src/Bytex.Cli -c Release
    dotnet build examples/community/tomiyato-second-opinion -c Release
    python examples/community/tomiyato-second-opinion/reproduce.py

Everything is written to ./second-opinion-work. Only the standard library is used and no key is needed.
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
WORK = pathlib.Path("second-opinion-work")
PLUGIN = HERE / "bin/Release/net10.0"
CLI = pathlib.Path("src/Bytex.Cli/bin/Release/net10.0/bytex.dll")
ARCHIVE = "https://data.binance.vision/data/spot/monthly/klines"
HOUR = 3_600_000
DAY = 24 * HOUR

FIRST = ["BTC", "ETH", "BNB", "XRP", "LTC", "ADA", "LINK", "SOL"]
SECOND = ["DOGE", "DOT", "AVAX", "ATOM", "TRX", "XLM", "ETC", "BCH"]
# The first monthly archive read for each coin: its first one on Binance, or October 2020 for the second eight.
SINCE = {"BTC": (2017, 8), "ETH": (2017, 8), "BNB": (2017, 11), "XRP": (2018, 5), "LTC": (2017, 12), "ADA": (2018, 4),
         "LINK": (2019, 1), "SOL": (2020, 8), **{coin: (2020, 10) for coin in SECOND}}

# The merged CSV files these results were computed from.
CSV_SHA256 = {
    "BTC": "e324c39626c619f5d51310d7da21a495a42532e76e246088c5ec80fc2b87f7dc",
    "ETH": "433046faaec14cc7a445d81185e9833f511e2aa7aa6e694d92da550fe162aabe",
    "BNB": "e12a598ed291bf0f75f801855311d3fc27c25fe6b2d36cc9add1e7f04148c956",
    "XRP": "aeac8f41db24add354d807521d8e53c851ef1831109373fa219d797921f9de0b",
    "LTC": "ec9b356d405b29577a1c39acb0f5f9c1a7431d2551a0f3344dd1c97adbd985ae",
    "ADA": "10af1629eec8a0f8adbc1619e2f6f6b99ddec6f6d6b313c5d56bc6f7cbeecb07",
    "LINK": "72f6324db02f2f83ba35d55ce8063ae001f1d0c2476a5053b7b31408ab68e1bd",
    "SOL": "d08012a264fa3118734bb30f216ea01e313dd8ec0f09398c6f3bb7cc9036b4f3",
    "DOGE": "a73181615c83d49fca0adaa59d29ad60d3d8b51120b87239ec4ec520427e99d5",
    "DOT": "3df5d6ec0e4e1eac30a0df7275e921fa92b17b413ecc1c2206bb7b8400709e91",
    "AVAX": "2c683abb5988aaf05c94f2073a60b4159117ab155f09392f6247f4707ec33b55",
    "ATOM": "aff46fa7b6d76a49ca0b923f0c9b475d69c4aa43fd8660bc453b84ea137d1a96",
    "TRX": "c855a318ac0d5ea80921523135f23869393db9286be4239963c76e6c048451b3",
    "XLM": "275759afec590e20d6b312b93e39ac7b5b68090f8355ea0e84dfaf8ca5c5208a",
    "ETC": "55b8c0cb8e934bc67579dc4e50c26f4c324f583e655da7eb0c234ac930397393",
    "BCH": "2ba31fe55a2c43dc55fbedda2c70fd2201de65b377a23c956e83508975bb7858",
}

END = "2026-12-01T00:00:00Z"
DEVELOPMENT = ("2017-08-17T00:00:00Z", "2023-01-01T00:00:00Z")
# The longest lookback is 80 days, so these two decide for the first time at midnight on 1 January 2023 and 2021.
TEST = ("2022-10-12T00:00:00Z", END)
TEST_SECOND = ("2020-10-12T00:00:00Z", END)
OWN, OTHERS = {"askOthers": False}, {"askOwn": False}
DOUBLE_FEE = {"feeModel": {"kind": "percent", "rate": 0.002}}
VOLATILE = {"runStarted", "runFinished", "elapsedSeconds"}
MAIN = "second-opinion"
RUNS = [
    (MAIN, FIRST, TEST, {}, {}),
    ("own-only", FIRST, TEST, OWN, {}),
    ("others-only", FIRST, TEST, OTHERS, {}),
    ("double-fee", FIRST, TEST, {}, DOUBLE_FEE),
    ("low-first", FIRST, TEST, {}, {"barExecution": "lowFirst"}),
    ("high-first", FIRST, TEST, {}, {"barExecution": "highFirst"}),
    ("no-stop", FIRST, TEST, {"stopDays": 0}, {}),
    ("stop-2", FIRST, TEST, {"stopDays": 2}, {}),
    ("stop-6", FIRST, TEST, {"stopDays": 6}, {}),
    ("shorter", FIRST, TEST, {"lookbackDays": [5, 10, 20, 40]}, {}),
    ("calm-1", FIRST, TEST, {"calmDayPercent": 1}, {}),
    ("calm-4", FIRST, TEST, {"calmDayPercent": 4}, {}),
    ("second", SECOND, TEST_SECOND, {}, {}),
    ("second-own-only", SECOND, TEST_SECOND, OWN, {}),
    ("second-others-only", SECOND, TEST_SECOND, OTHERS, {}),
    ("second-double-fee", SECOND, TEST_SECOND, {}, DOUBLE_FEE),
    ("dev", FIRST, DEVELOPMENT, {}, {}),
    ("dev-own-only", FIRST, DEVELOPMENT, OWN, {}),
    ("dev-others-only", FIRST, DEVELOPMENT, OTHERS, {}),
    ("dev-no-stop", FIRST, DEVELOPMENT, {"stopDays": 0}, {}),
    ("dev-shorter", FIRST, DEVELOPMENT, {"lookbackDays": [5, 10, 20, 40]}, {}),
    ("dev-longer", FIRST, DEVELOPMENT, {"lookbackDays": [20, 40, 80, 160]}, {}),
]


def fetch(url):
    for attempt in range(4):
        try:
            with urllib.request.urlopen(url, timeout=60) as reply:
                return reply.read()
        except OSError:
            if attempt == 3:
                raise


def months(coin):
    return [f"{y}-{m:02d}" for y in range(2017, 2027) for m in range(1, 13) if SINCE[coin] <= (y, m) <= (2026, 11)]


def month(coin, name):
    """One monthly archive, checked against the SHA-256 that Binance publishes beside it."""
    file = f"{coin}USDT-1h-{name}.zip"
    path = WORK / "archive" / file
    if not path.exists():
        url = f"{ARCHIVE}/{coin}USDT/1h/{file}"
        data = fetch(url)
        if hashlib.sha256(data).hexdigest() != fetch(url + ".CHECKSUM").split()[0].decode():
            raise SystemExit(f"checksum mismatch: {file}")
        path.write_bytes(data)
    with zipfile.ZipFile(path) as archive:
        text = archive.read(archive.namelist()[0]).decode()
    rows = [row for row in csv.reader(io.StringIO(text)) if row and row[0].isdigit()]
    # Spot archives switched from milliseconds to microseconds in January 2025.
    return [(int(r[0]) // (1000 if len(r[0]) > 13 else 1), *r[1:6]) for r in rows]


def prepare(coin):
    with concurrent.futures.ThreadPoolExecutor(16) as pool:
        rows = [row for part in pool.map(lambda name: month(coin, name), months(coin)) for row in part]
    lines = ["timestamp,open,high,low,close,volume"]
    # The Engine stamps a bar at its close; the archive stamps it at its open.
    lines += [",".join([str(opened + HOUR), *values]) for opened, *values in rows]
    path = WORK / f"{coin}.csv"
    path.write_bytes(("\n".join(lines) + "\n").encode())
    digest = hashlib.sha256(path.read_bytes()).hexdigest()
    print(f"{path}  {len(rows)} bars  sha256 {digest}", flush=True)
    if digest != CSV_SHA256[coin]:
        raise SystemExit(f"{coin}: the archive no longer gives the file these results were computed from")
    catalog = str(WORK / "catalog")
    bytex("catalog", "add-instrument", "--path", catalog, "--file", str(HERE / "instruments" / f"{coin}USDT.instrument"))
    bytex("catalog", "import-csv", "--path", catalog, "--file", str(path), "--kind", "bars", "--instrument",
          f"bx-market:v2/BINANCE/{coin}USDT", "--candle-series", series(coin), "--timestamp-format", "unix_ms")


def series(coin):
    return f"bx-candle:v2/BINANCE/{coin}USDT/hour/1/last/provider"


def bytex(*args):
    done = subprocess.run(["dotnet", str(CLI), "--log-level", "Error", *args], capture_output=True, text=True)
    if done.returncode:
        raise SystemExit(f"bytex {' '.join(args)}\n{done.stdout}\n{done.stderr}")


def run(name, coins, period, parameters, venue):
    config = json.loads((HERE / "backtest.json").read_text(encoding="utf-8"))
    config["engine"]["runId"] = name
    config["start"], config["end"] = period
    config["venues"][0].update(venue)
    data, payload = config["data"][0], config["strategies"][0]["payload"]
    config["data"] = [{**data, "catalogPath": str(WORK / "catalog"), "candleSeries": series(coin)} for coin in coins]
    payload.update({"candleSeries": [series(coin) for coin in coins], **parameters})
    (WORK / f"{name}.json").write_text(json.dumps(config), encoding="utf-8")
    bytex("--plugins", str(PLUGIN), "backtest", "--config", str(WORK / f"{name}.json"), "--output", str(WORK / "reports"))
    return json.loads((WORK / "reports" / name / "result.json").read_text(encoding="utf-8"))


def usdt(result):
    return next(c for c in result["currencies"] if c["currency"] == "USDT")


def day_of(text):
    return int(datetime.datetime.fromisoformat(text.replace("Z", "+00:00")).timestamp() * 1000) // DAY


def account_by_day(result, first):
    """The account at each midnight, from the first decision on."""
    curves = result["equityCurves"]
    points = next(iter(curves.values())) if isinstance(curves, dict) else curves
    points = points[0] if isinstance(points[0], list) else points
    days = {}
    for point in points:
        days.setdefault(point["timestamp"] // (DAY * 1_000_000), float(point["equity"]))
    return [(day, days[day]) for day in sorted(days) if day >= first]


def held_by_day(coins, first):
    """The same coins bought in equal parts at the first decision and never touched again. No fee is charged."""
    closes = {}
    for coin in coins:
        with open(WORK / f"{coin}.csv", encoding="utf-8") as file:
            for row in csv.DictReader(file):
                if int(row["timestamp"]) % DAY == 0:
                    closes.setdefault(int(row["timestamp"]) // DAY, {})[coin] = float(row["close"])
    start = closes[first]
    return [(day, sum(closes[day][c] / start[c] for c in coins) / len(coins))
            for day in sorted(closes) if first <= day <= day_of(END) and len(closes[day].keys() & set(coins)) == len(coins)]


def measure(curve):
    values = [value for _, value in curve]
    daily = [b / a - 1 for a, b in zip(values, values[1:])]
    mean = sum(daily) / len(daily)
    spread = math.sqrt(sum((x - mean) ** 2 for x in daily) / len(daily))
    peak = fall = 0.0
    for value in values:
        peak = max(peak, value)
        fall = max(fall, 1 - value / peak)
    return values[-1] / values[0] - 1, mean / spread * math.sqrt(365), fall, mean / spread * math.sqrt(len(daily))


def years(curve):
    last = {}
    for day, value in curve:
        # The value at midnight on 1 January closes the year before.
        last[(datetime.date(1970, 1, 1) + datetime.timedelta(day - 1)).year] = value
    before, out = curve[0][1], []
    for year, value in sorted(last.items()):
        if value != before:
            out.append((year, value / before - 1))
        before = value
    return out


def show(results):
    print(f"\n{'run':<19} {'end, USDT':>12} {'return':>9} {'max DD':>7} {'PF':>5} {'trades':>6} {'won':>6} {'average':>8}")
    for name, result in results.items():
        money, trades = usdt(result), result["trades"]
        print(f"{name:<19} {money['endingBalance']:>12,.2f} {money['returnPercent']:>8.2f}% {money['maxDrawdownPercent']:>6.2f}% "
              f"{money['profitFactor']:>5.2f} {trades['closedPositions']:>6} {trades['winRate']:>6.1%} {trades['averageReturn']:>+8.2%}")
    for name, coins, first in ((MAIN, FIRST, "2023-01-01T00:00:00Z"), ("second", SECOND, "2021-01-01T00:00:00Z")):
        print(f"\nFrom {first[:10]}, by day{'':<8} {'return':>9} {'Sharpe':>7} {'max DD':>7} {'t':>5}")
        start = day_of(first)
        held = held_by_day(coins, start)
        runs = [name, *(other for other in results if other in ((OWN_NAMES if name == MAIN else SECOND_NAMES)))]
        for label, curve in [*((r, account_by_day(results[r], start)) for r in runs), ("bought and held", held)]:
            gain, sharpe, fall, t = measure(curve)
            print(f"{label:<27} {gain:>+9.2%} {sharpe:>7.2f} {fall:>7.2%} {t:>5.2f}")
        for label, curve in ((name, account_by_day(results[name], start)), ("bought and held", held)):
            print(f"{label}: " + "  ".join(f"{year} {gain:+.1%}" for year, gain in years(curve)))
        profit = {}
        for position in results[name]["positions"]:
            coin = position["marketKey"].split("/")[-1][:-4]
            profit[coin] = profit.get(coin, 0) + float(position["realizedPnl"].split()[0])
        print("profit by coin, USDT: " + "  ".join(f"{coin} {profit.get(coin, 0):+,.0f}" for coin in coins))


OWN_NAMES = ("own-only", "others-only")
SECOND_NAMES = ("second-own-only", "second-others-only")


def check(result):
    """The main run against the submitted result.json, field by field. Only the clock readings may differ."""
    mine, submitted = result, json.loads((HERE / "result.json").read_text(encoding="utf-8"))
    differs = sorted(key for key in mine.keys() | submitted.keys() if key not in VOLATILE and mine.get(key) != submitted.get(key))
    print("\nresult.json: " + (f"DIFFERS in {', '.join(differs)}" if differs else "reproduced exactly"))
    return 1 if differs else 0


def main():
    if not CLI.exists():
        raise SystemExit("build the CLI first: dotnet build src/Bytex.Cli -c Release")
    if not (PLUGIN / "SecondOpinion.dll").exists():
        raise SystemExit("build the strategy first: dotnet build examples/community/tomiyato-second-opinion -c Release")
    (WORK / "archive").mkdir(parents=True, exist_ok=True)
    for coin in FIRST + SECOND:
        prepare(coin)
    # Each run is its own process with its own report directory, so a few can share the machine.
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        results = dict(zip([r[0] for r in RUNS], pool.map(lambda r: run(*r), RUNS)))
    show(results)
    return check(results[MAIN])


if __name__ == "__main__":
    sys.exit(main())
