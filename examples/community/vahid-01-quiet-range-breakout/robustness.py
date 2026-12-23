"""Re-run the strategy on other markets, periods, fee levels and settings, and print the README tables.

Run from the repository root after `dotnet build`, with btcusdt-1h.csv, ethusdt-1h.csv and
solusdt-1h.csv (written by fetch_data.py) in the current directory:

    python examples/community/vahid-01-quiet-range-breakout/robustness.py

It builds its own catalog in ./robustness/catalog and writes every config it runs to ./robustness,
so the main ./catalog and ./reports are left alone.  Standard library only.
"""
import csv
import json
import os
import shutil
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
WORK = "robustness"
CLI = ["dotnet", "run", "--no-build", "--project", "src/Bytex.Cli", "--", "--log-level", "Warning"]
SPLIT = "2025-01-01T00:00:00Z"
SPLIT_MS = 1735689600000
# symbol: (size precision, size increment) as Binance spot lists them
MARKETS = {"BTCUSDT": (5, "0.00001"), "ETHUSDT": (4, "0.0001"), "SOLUSDT": (3, "0.001")}
PERIODS = {"2023-01 to 2026-11": {}, "2023-01 to 2024-12": {"end": SPLIT}, "2025-01 to 2026-11": {"start": SPLIT}}


def cli(*args):
    done = subprocess.run(CLI + list(args), capture_output=True, text=True)
    if done.returncode != 0:
        raise SystemExit(f"bytex {' '.join(args)} failed:\n{done.stdout[-2000:]}\n{done.stderr[-2000:]}")


def read_json(path):
    with open(path, encoding="utf-8-sig") as handle:
        return json.load(handle)


def write_json(path, value):
    with open(path, "w", encoding="utf-8", newline="\n") as handle:
        json.dump(value, handle, indent=2)


def prepare(symbol):
    """Add the instrument and its candles to the catalog; write the document for this market."""
    base = symbol[:-4]
    instrument = read_json(os.path.join(HERE, "instrument.json"))
    precision, increment = MARKETS[symbol]
    instrument.update(id=f"bx-market:v2/BINANCE/{symbol}", rawSymbol=symbol, baseCurrency=base,
                      sizePrecision=precision, sizeIncrement=increment, lotSize=increment, minQuantity=increment)
    path = f"{WORK}/instrument-{symbol}.json"
    write_json(path, instrument)
    data = f"{symbol.lower()}-1h.csv"
    if not os.path.exists(data):
        raise SystemExit(f"{data} is missing: python {os.path.relpath(HERE)}/fetch_data.py {data} 2023-01 2026-11 {symbol}")
    cli("catalog", "add-instrument", "--path", f"{WORK}/catalog", "--file", path)
    cli("catalog", "import-csv", "--path", f"{WORK}/catalog", "--file", data, "--kind", "bars",
        "--instrument", instrument["id"], "--candle-series", f"bx-candle:v2/BINANCE/{symbol}/hour/1/last/provider",
        "--timestamp-format", "unix_ms")
    document = read_json(os.path.join(HERE, "strategy.json"))
    document["instruments"][0]["marketKey"] = instrument["id"]
    write_json(f"{WORK}/strategy-{symbol}.json", document)


def hold(symbol, period):
    """Buy-and-hold return over the same bars, from the CSV."""
    with open(f"{symbol.lower()}-1h.csv") as handle:
        rows = [(int(r["timestamp"]), float(r["close"])) for r in csv.DictReader(handle)]
    middle = next(close for stamp, close in rows if stamp >= SPLIT_MS)
    first = middle if "start" in period else rows[0][1]
    last = middle if "end" in period else rows[-1][1]
    return (last / first - 1) * 100


def backtest(symbol, name, period=None, overrides=None, fee=None):
    config = read_json(os.path.join(HERE, "backtest.json"))
    config["engine"]["runId"] = name
    config["outputDirectory"] = f"./{WORK}/reports"
    config["data"][0].update(catalogPath=f"./{WORK}/catalog",
                             candleSeries=f"bx-candle:v2/BINANCE/{symbol}/hour/1/last/provider")
    payload = config["strategies"][0]["payload"]
    payload["documentPath"] = f"./{WORK}/strategy-{symbol}.json"
    if overrides:
        payload["parameterOverrides"] = overrides
    if fee is not None:
        config["venues"][0]["fees"] = {"mode": "custom", "maker": fee, "taker": fee}
    config.update(period or {})
    write_json(f"{WORK}/{name}.json", config)
    cli("backtest", "--config", f"{WORK}/{name}.json", "--output", f"./{WORK}/reports")
    result = read_json(f"{WORK}/reports/{name}/result.json")
    quote = next(c for c in result["currencies"] if c["currency"] == "USDT")
    return (f"{result['trades']['closedPositions']} | {quote['returnPercent']:+.2f}% | "
            f"{quote['maxDrawdownPercent']:.2f}% | {quote['profitFactor']:.2f}")


def main():
    if not os.path.exists("src/Bytex.Cli"):
        raise SystemExit("run this from the repository root")
    shutil.rmtree(WORK, ignore_errors=True)
    os.makedirs(WORK)
    for symbol in MARKETS:
        prepare(symbol)

    print("Markets and periods, the document's own parameters\n")
    print("| Market | Period | Positions | Net return | Max drawdown | Profit factor | Buy and hold |")
    print("| --- | --- | ---: | ---: | ---: | ---: | ---: |")
    for symbol in MARKETS:
        for index, (label, period) in enumerate(PERIODS.items()):
            row = backtest(symbol, f"{symbol.lower()}-p{index}", period)
            print(f"| {symbol} | {label} | {row} | {hold(symbol, period):+.1f}% |", flush=True)

    print("\nFee level, BTCUSDT, 2023-01 to 2026-11\n")
    print("| Fee per side | Positions | Net return | Max drawdown | Profit factor |")
    print("| --- | ---: | ---: | ---: | ---: |")
    for label, fee in (("0.05%", 0.0005), ("0.10% (as submitted)", 0.001), ("0.20%", 0.002)):
        print(f"| {label} | {backtest('BTCUSDT', f'btc-fee-{fee}', fee=fee)} |", flush=True)

    print("\nOne parameter changed at a time, BTCUSDT, 2023-01 to 2026-11\n")
    print("| Change | Positions | Net return | Max drawdown | Profit factor |")
    print("| --- | ---: | ---: | ---: | ---: |")
    changes = (("None (as submitted)", {}), ("Channel 16 bars", {"channel": 16}), ("Channel 36 bars", {"channel": 36}),
               ("Channel 48 bars", {"channel": 48}), ("Trend EMA 100", {"trend": 100}), ("Trend EMA 300", {"trend": 300}),
               ("Trail 2 ATR", {"trailAtr": 2}), ("Trail 4 ATR", {"trailAtr": 4}), ("Trail 6 ATR", {"trailAtr": 6}),
               ("Width z-score under 0.5", {"widthZ": 0.5}), ("Width z-score under -0.5", {"widthZ": -0.5}),
               ("Width filter off (z-score under 11)", {"widthZ": 11}))
    for index, (label, overrides) in enumerate(changes):
        print(f"| {label} | {backtest('BTCUSDT', f'btc-change-{index}', overrides=overrides)} |", flush=True)

    print("\nTwo changes that were tried and not adopted\n")
    print("| Market | Setting | Period | Positions | Net return | Max drawdown | Profit factor |")
    print("| --- | --- | --- | ---: | ---: | ---: | ---: |")
    trials = (("width filter off", {"widthZ": 11}, "off"), ("trail 6 ATR", {"trailAtr": 6}, "trail6"))
    for symbol in MARKETS:
        for setting, overrides, tag in trials:
            for index, (label, period) in list(enumerate(PERIODS.items()))[1:]:
                row = backtest(symbol, f"{symbol.lower()}-{tag}-p{index}", period, overrides)
                print(f"| {symbol} | {setting} | {label} | {row} |", flush=True)


if __name__ == "__main__":
    sys.exit(main())
