"""Reproduce the Engine report, the experiment table and the trade-by-trade evidence."""
import csv
import json
import os
import subprocess
import sys
from copy import deepcopy
from itertools import combinations
from pathlib import Path

from audit import Ledger, Market, read_report, utc, verify

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
OBJ = HERE / "obj"
BUILD = Path("bin/Release/net10.0")
CLI = ROOT / "src/Bytex.Cli" / BUILD / ("bytex.exe" if os.name == "nt" else "bytex")
CONTROLS = ("equalDays", "uncapped", "priceOnly")


def experiments(base):
    yield "primary", base, 10
    flip = deepcopy(base)
    flip["data"].reverse()
    yield "reverse", flip, 10
    w = base["strategies"][0]["payload"]["window"]
    cases = [
        ("costs", 30, 10, {}),
        ("lag", 10, 10, {"lagHours": 6}),
        ("stress", 30, 10, {"lagHours": 6}),
        ("small", 10, 1, {}),
        ("shorter", 10, 10, {"window": w - 7}),
        ("longer", 10, 10, {"window": w + 7}),
        ("fixed", 10, 10, {"fixedSize": True}),
    ]
    cases.extend((mode, 10, 10, {"variant": mode}) for mode in CONTROLS)
    for label, fee, participation, changes in cases:
        case = deepcopy(base)
        for stream in case["data"]:
            stream["catalogPath"] = stream["catalogPath"].removesuffix("cat10") + "cat" + str(fee)
        case["venues"][0]["barVolumeShare"] = participation / 100
        case["strategies"][0]["payload"].update(changes)
        yield label, case, fee


def engine(label, config):
    directory = OBJ / "replays" / label
    directory.mkdir(parents=True, exist_ok=True)
    config_path = HERE / "backtest.json"
    if label != "primary":
        config_path = directory / "case.json"
        config_path.write_text(json.dumps(config, indent=2) + "\n")
    log = directory / "cli.log"
    with log.open("w") as stream:
        run = subprocess.run([CLI, "--plugins", HERE / BUILD, "backtest", "--config", config_path,
                              "--output", directory], cwd=ROOT, check=False, stdout=stream, stderr=subprocess.STDOUT)
    if run.returncode:
        raise RuntimeError(f"{label} failed. See {log}")
    return read_report(directory / config["engine"]["runId"] / "result.json")


def save_table(name, header, rows):
    path = OBJ / name
    with path.open("w", newline="", encoding="utf-8") as f:
        writer = csv.writer(f, lineterminator="\n")
        writer.writerow(header.split())
        writer.writerows(rows)
    if path.read_text() != (HERE / name).read_text():
        raise ValueError(f"{name} does not reproduce. Inspect {path}")


def totals(label, run):
    return [label, len(run.fills), len(run.trades), sum(t.net > 0 for t in run.trades), run.cap_hits,
            f"{run.fees:.8f}", f"{run.cash:.8f}", f"{run.pct:.6f}", f"{run.dd:.6f}"]


def trade_rows(run):
    for t in run.trades:
        yield [t.symbol, utc(t.signal), utc(t.buy), utc(t.exit_signal), utc(t.sell), t.reason,
               f"{t.fraction:.8f}", f"{t.before:.8f}", f"{t.fees:.8f}", f"{t.net:.8f}", f"{t.after:.8f}"]


def omissions(base, run):
    # Hold all other signal dates fixed and let every later order use the new cash balance.
    signals = {t.signal for t in run.trades}
    for count in (1, 2):
        for deleted in combinations(run.trades, count):
            allowed = signals - {t.signal for t in deleted}
            trial = Ledger(run.tape, base, 10, allowed=allowed, keep_curve=False)
            assert trial.flat and {t.signal for t in trial.trades} == allowed
            assert [(t.symbol, t.buy, t.sell) for t in trial.trades] == [
                (t.symbol, t.buy, t.sell) for t in run.trades if t.signal in allowed]
            yield [count, "+".join(utc(t.signal) for t in deleted), "+".join(t.symbol for t in deleted),
                   f"{trial.cash:.8f}", f"{trial.pct:.6f}", f"{trial.dd:.6f}"]


def main():
    if not __debug__:
        raise RuntimeError("Run Python with assertions enabled")
    quick = sys.argv[1:] == ["--primary"]
    if sys.argv[1:] and not quick:
        raise ValueError("Optional argument is --primary")
    base = json.loads((HERE / "backtest.json").read_text())
    symbols = [s.split("/")[2][:-4] for s in base["strategies"][0]["payload"]["series"]]
    market = Market(OBJ, symbols)
    saved = read_report(HERE / "result.json")
    totals_rows = []
    for label, case, fee in experiments(base):
        actual = engine(label, case)
        if label in ("primary", "reverse") and actual != saved:
            raise ValueError(f"Unexpected change in {label} result")
        run = Ledger(market, case, fee)
        verify(run, actual)
        print(f"{label}  {run.pct:+.2f}% net  {run.dd:.2f}% drawdown  "
              f"{len(run.fills)} fills  {len(run.curve)} hourly marks", flush=True)
        if label == "primary":
            save_table("trades.csv", "asset signal buy exit_signal last_sale exit_reason allocation "
                       "initial_usdt fees_usdt pnl_usdt ending_usdt", trade_rows(run))
            if quick:
                return
            save_table("omissions.csv", "removed signals assets ending_usdt return_pct drawdown_pct", omissions(base, run))
        totals_rows.append(totals(label, run))
    save_table("runs.csv", "case fills positions winners partial_fills fees_usdt ending_usdt return_pct drawdown_pct",
               totals_rows)


if __name__ == "__main__":
    main()
