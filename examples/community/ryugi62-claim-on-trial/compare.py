#!/usr/bin/env python3
"""Runs backtest.json on each market with the stop on and off, and prints one line per run.

Usage, from the repository root: python3 compare.py <command that starts the CLI> ...
"""
import json
import pathlib
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor

here = pathlib.Path(__file__).parent
base = (here / "backtest.json").read_text("utf-8")


def run(job):
    symbol, stop = job
    config = json.loads(base.replace("BTCUSDT", symbol))
    config["engine"]["runId"] = name = f"{symbol}-{'stop' if stop else 'never-stop'}"
    config["strategies"][0]["payload"]["stopWhenRefuted"] = stop
    path = pathlib.Path("claim-data") / f"{name}.config.json"
    path.write_text(json.dumps(config), "utf-8")
    done = subprocess.run([*sys.argv[1:], "--plugins", "claim-plugin", "backtest", "--config", path, "--output", "claim-reports"],
                          capture_output=True, text=True)
    refuted = [line.split("] ")[-1] for line in done.stdout.splitlines() + done.stderr.splitlines() if "refuted" in line]
    if done.returncode:
        raise SystemExit(done.stdout + done.stderr)
    result = json.loads(pathlib.Path("claim-reports", name, "result.json").read_text("utf-8"))
    money = next(c for c in result["currencies"] if c["currency"] == "USDT")
    trades = result["trades"]
    last = max((p["tsClosed"] for p in result["positions"]), default=0)
    return (name, trades["totalPositions"], trades["winners"], f"{money['endingBalance']:.2f}", f"{money['totalCommissions']:.2f}",
            f"{money['maxDrawdownPercent']:.2f}%", last, "; ".join(refuted))


with ThreadPoolExecutor(4) as pool:
    for row in pool.map(run, [(s, stop) for s in ("BTCUSDT", "ETHUSDT", "BNBUSDT", "XRPUSDT") for stop in (True, False)]):
        print(*row, sep=" | ")
