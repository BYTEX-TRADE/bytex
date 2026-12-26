#!/usr/bin/env python3
"""Runs variants of a config through the Engine CLI, three at a time. Standard library only.

sweep.py CONFIG SET     SET is grid, controls or neighbours. Run it from the repository root.
"""
import copy
import itertools
import json
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

HERE = Path(__file__).resolve().parent.parent
OUT = Path("data/residual-momentum/sweep")
LOOKBACK, ENTRY, GATE = [30, 60, 90], [1.0, 1.5, 2.0], [0.60, 0.75, 1.0]


def grid(_):
    for days, entry, gate in itertools.product(LOOKBACK, ENTRY, GATE):
        yield f"L{days}-E{entry}-G{gate:.2f}", {"lookbackDays": days, "entryT": entry, "maxMeanRSquared": gate}, None


def controls(_):
    yield "base", {}, None
    yield "raw-momentum", {"removeBtc": False}, None
    yield "gate-off", {"maxMeanRSquared": 1.0}, None
    yield "no-stop", {"stopSigmas": 1000}, None
    yield "no-brake", {"maxDrawdown": 0.99}, None
    yield "fill-at-close", {"fillAtNextOpen": False}, None
    for rate in (0.0, 0.0005, 0.002, 0.003):
        yield f"cost-{rate * 100:.2f}pct", {}, rate


def neighbours(base):
    for days in (0.75, 1.25):
        yield f"lookback-{int(base['lookbackDays'] * days)}", {"lookbackDays": int(base["lookbackDays"] * days)}, None
    for shift in (-0.25, 0.25):
        yield f"entry-{base['entryT'] + shift}", {"entryT": base["entryT"] + shift}, None
    for shift in (-0.05, 0.05):
        yield f"gate-{base['maxMeanRSquared'] + shift:.2f}", {"maxMeanRSquared": round(base["maxMeanRSquared"] + shift, 2)}, None
    for name, low, high in (("stopSigmas", 3, 5), ("rebalanceBand", 0.15, 0.45), ("targetVol", 0.10, 0.20)):
        yield f"{name}-{low}", {name: low}, None
        yield f"{name}-{high}", {name: high}, None


def run(job):
    name, config = job
    folder = OUT / name
    folder.mkdir(parents=True, exist_ok=True)
    (folder / "config.json").write_text(json.dumps(config))
    command = ["dotnet", "src/Bytex.Cli/bin/Release/net10.0/bytex.dll", "--plugins", str(HERE / "strategy/bin/Release/net10.0"),
               "backtest", "--config", str(folder / "config.json"), "--output", str(OUT)]
    with open(folder / "log.txt", "w") as log:
        subprocess.run(command, stdout=log, stderr=log, check=True)
    return str(folder / "result.json")


def main(path, which):
    base = json.loads(Path(path).read_text())
    prefix = base["engine"]["runId"]
    jobs = []
    for name, change, rate in globals()[which](base["strategies"][0]["payload"]):
        config = copy.deepcopy(base)
        config["engine"]["runId"] = f"{prefix}-{name}"
        config["strategies"][0]["payload"].update(change)
        if rate is not None:
            config["venues"][0]["feeModel"]["rate"] = rate
        jobs.append((config["engine"]["runId"], config))
    with ThreadPoolExecutor(3) as pool:
        results = list(pool.map(run, jobs))
    subprocess.run([sys.executable, "-I", str(HERE / "tools/report.py"), "summary", *results], check=True)


if __name__ == "__main__":
    main(*sys.argv[1:])
