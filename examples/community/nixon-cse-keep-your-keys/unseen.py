#!/usr/bin/env python3
"""Run the rules, unchanged, on years they were not chosen on. PASS_MARKS.md says what counts as a pass.

  python3 unseen.py prepare            fetch the prices and write the run configurations into ./unseen
  python3 unseen.py check ./reports    compare Bytex's reports with the marks
"""
import csv, datetime, json, pathlib, sys

import check, get_data

HERE = pathlib.Path(__file__).parent
SETS = {"btc": ("BTCUSDT", "2017-08", "2018-09", "2022-06"), "eth": ("ETHUSDT", "2017-08", "2018-09", "2022-06")}
FREEZES = {
    "kucoin-freeze": ("2020-09-25T19:20:00Z", "2020-10-07T08:00:00Z"),
    "okex-freeze": ("2020-10-16T03:00:00Z", "2020-11-26T08:00:00Z"),
}
DAY, NANOS_PER_YEAR = 86_400_000, 365.25 * 86_400e9


def prepare(name, symbol, warm_up, first, last):
    folder = pathlib.Path("unseen") / name
    cache = folder / "binance"
    cache.mkdir(parents=True, exist_ok=True)
    files = {month: get_data.fetch(symbol, month, cache) for month in get_data.months(warm_up, last)}
    get_data.prepare(symbol, [path for month, path in files.items() if month >= first], folder)
    with (folder / "earlier-closes.csv").open("w", newline="") as f:
        writer = csv.writer(f, lineterminator="\n")
        writer.writerow(["day", "close"])
        for month, path in files.items():
            for row in get_data.candles(path) if month < first else ():
                if row[0] % DAY == 0:
                    ended = datetime.datetime.fromtimestamp(row[0] / 1000 - 1, datetime.timezone.utc)
                    writer.writerow([ended.date(), row[4]])
    write_runs(name, symbol, folder)


def write_runs(name, symbol, folder):
    """The published configurations with another market, other years and the two freezes. Nothing else changes."""
    main = json.loads((HERE / "backtest.json").read_text())
    others = {run["engine"]["runId"]: run for run in json.loads((HERE / "comparisons.json").read_text())}
    sources = {key: others[f"kyk-{key}"] for key in ("nobody-fails", "one-exchange")}
    sources["test-payment"] = others["kyk-test-payment-nobody-fails"]
    runs = []
    for key, source in (sources | {freeze: main for freeze in FREEZES}).items():
        run = json.loads(json.dumps(source).replace(source["engine"]["runId"] + '"', f'{name}-{key}"'))
        run = json.loads(json.dumps(run).replace("BTCUSDT", symbol).replace("0 BTC", f"0 {symbol[:3]}"))
        for data in run["data"]:
            data["catalogPath"] = f"./unseen/{name}/catalog"
        payload = run["strategies"][0]["payload"]
        payload["earlierClosesPath"] = f"{folder}/earlier-closes.csv"
        payload["receiptsPath"] = f"./reports/{name}-{key}-receipts.csv"
        if key in FREEZES:
            rule = run["venues"][3]["modules"][0]["parameters"]
            rule["stopsPayingFrom"], rule["paysAgainFrom"] = FREEZES[key]
        runs.append(run)
    (folder / "runs.json").write_text(json.dumps(runs, indent=2) + "\n")


def swaps_during(reports, run, start, end):
    with (reports / f"{run}-receipts.csv").open() as f:
        rows = {row["decidedAt"]: float(row["bitcoinMoved"]) for row in csv.DictReader(f)}
    return {time: moved for time, moved in rows.items() if start <= time.replace(" ", "T") < end}


def marks(name, reports):
    prices = check.closes(pathlib.Path("unseen") / name)
    results = {key: check.load(reports, f"{name}-{key}") for key in ("nobody-fails", "one-exchange", "test-payment", *FREEZES)}
    end = {}
    for key, result in results.items():
        if result is None:
            raise SystemExit(f"No report for: {name}-{key}")
        _, end[key] = check.figures(result, prices)
    ours = results["nobody-fails"]
    curves = {key: check.equity(results[key], prices) for key in results}
    held = {k: check.most_held(results[k]["moduleCharges"], curves[k], prices) for k in ("nobody-fails", "test-payment")}
    years = (ours["backtestEnd"] - ours["backtestStart"]) / NANOS_PER_YEAR
    cost = 1 - (end["nobody-fails"] / end["one-exchange"]) ** (1 / years)
    fall, holding = check.deepest_fall(curves["nobody-fails"].values()), check.holding(prices)
    yield 1, "Worst loss", f"{held['nobody-fails']:.1%}", held["nobody-fails"] <= 0.045
    yield 2, "Yearly cost", f"{cost:.2%}", cost <= 0.025
    yield 3, "Deepest fall", f"{fall:.1%}, holding {holding['fall']}", fall <= 0.6 * float(holding["fall"][:-1]) / 100
    for key, (start, stop) in FREEZES.items():
        charges = [c for c in results[key]["moduleCharges"] if c["reason"].endswith("EXCHANGE3 to WALLET: written off")]
        lost = sum(check.written_off(c, prices) / curves[key][c["timestamp"]] for c in charges)
        calm, frozen = (swaps_during(reports, f"{name}-{k}", start, stop) for k in ("nobody-fails", key))
        finished = calm.keys() == frozen.keys() and all(frozen[t] >= 0.95 * calm[t] for t in calm)
        yield 4, key, f"{lost:.2%} written off, {len(calm)} swaps during it", lost <= 0.011 and finished
    yield 5, "Against a test payment", f"{held['nobody-fails']:.1%} against {held['test-payment']:.1%}", (
        held["nobody-fails"] <= held["test-payment"] / 2)
    yield "", "Final value", f"${end['nobody-fails']:,.0f}, holding {holding['end']}", None


def main():
    if sys.argv[1:] == ["prepare"]:
        for name, arguments in SETS.items():
            prepare(name, *arguments)
    elif len(sys.argv) == 3 and sys.argv[1] == "check":
        tables = {name: list(marks(name, pathlib.Path(sys.argv[2]))) for name in SETS}
        for name, rows in tables.items():
            print(f"\n{name.upper()}\n\n| Mark | What | Result | Passed |\n|---|---|---|---|")
            for number, what, result, passed in rows:
                print(f"| {number} | {what} | {result} | {'' if passed is None else 'yes' if passed else 'NO'} |")
    else:
        raise SystemExit(__doc__)


if __name__ == "__main__":
    main()
