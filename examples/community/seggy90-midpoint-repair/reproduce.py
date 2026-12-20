"""Validate, run twice and compare the full reports using the Bytex CLI."""

import argparse
import json
import shutil
import subprocess
import sys
import tempfile
from decimal import Decimal
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[2]
CLI = REPO / "src/Bytex.Cli/bin/Release/net10.0/bytex.dll"


def stable(path):
    run = json.loads(path.read_text(encoding="utf-8-sig"), parse_float=Decimal)
    for field in ("runStarted", "runFinished", "elapsedSeconds"):
        del run[field]
    if run["faultedStrategies"] or run["trades"]["openPositions"]:
        raise RuntimeError(f"Check faults and open positions in {path}")
    return run


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--cache", type=Path, default=REPO / "out/midpoint-archives")
    parser.add_argument("--comparisons", action="store_true")
    args = parser.parse_args()
    if not CLI.is_file():
        raise SystemExit("Run dotnet build -c Release from the repository root first.")
    (REPO / "out").mkdir(exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix="midpoint-", dir=REPO / "out"))
    print("Run directory", work, flush=True)
    entry = HERE.relative_to(REPO)
    (work / entry).mkdir(parents=True)
    for name in ("strategy", "backtest", "control", "prior"):
        shutil.copyfile(HERE / (name + ".json"), work / entry / (name + ".json"))

    def cli(*params):
        subprocess.run(
            ["dotnet", CLI, "--log-level", "Warning", *params], cwd=work, check=True
        )

    def catalog(name):
        params = ["--prior"] if name == "prior" else []
        subprocess.run(
            [sys.executable, HERE / "prepare.py", args.cache.resolve(), *params],
            cwd=work,
            check=True,
        )
        path = name + "-catalog"
        cli(
            "catalog",
            "add-instrument",
            "--path",
            path,
            "--file",
            "midpoint-instrument.json",
        )
        cli(
            "catalog",
            "import-csv",
            "--path",
            path,
            "--file",
            name + ".csv",
            "--kind",
            "bars",
            "--instrument",
            "bx-market:v2/SIM/BTCUSDT",
            "--candle-series",
            "bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider",
            "--timestamp-format",
            "unix_ms",
        )
        cli(
            "documents",
            "validate",
            "--document",
            entry / "strategy.json",
            "--catalog",
            path,
        )

    def run(name, dest):
        cli("backtest", "--config", entry / (name + ".json"), "--output", dest)
        return stable(work / dest / "midpoint-repair/result.json")

    cli("documents", "validate", "--document", entry / "strategy.json")
    catalog("midpoint")
    first = run("backtest", "first")
    second = run("backtest", "second")
    if first != second:
        raise RuntimeError("Replay mismatch")
    if args.comparisons:
        run("control", "control")
        catalog("prior")
        run("prior", "prior")
        for mode in ("highFirst", "lowFirst"):
            config = json.loads((HERE / "backtest.json").read_text())
            config["venues"][0]["barExecution"] = mode
            (work / entry / (mode + ".json")).write_text(json.dumps(config))
            run(mode, mode)
    saved = stable(HERE / "result.json")
    if first != saved:
        changed = sorted(
            k for k in first.keys() | saved.keys() if first.get(k) != saved.get(k)
        )
        raise RuntimeError(f"Saved report differs in {changed}")
    subprocess.run([sys.executable, HERE / "test_signal.py"], cwd=work, check=True)
    print("Both replays match result.json except wall-clock fields.")


if __name__ == "__main__":
    main()
