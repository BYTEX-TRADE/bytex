#!/usr/bin/env python3
"""Runs the out-of-sample controls of PROTOCOL.md: the headline backtest.json with one thing changed at a time.

    python3 examples/community/babyhex7-liquidity-gated-book-pressure/research/oos_controls.py

Run from the repository root after prepare-data.sh and the plugin build in README.md. Each variant is written to
./reports-lgbp/oos-controls/<name>.json, run with the engine, and summarised from its own result.json and the
strategy's SUMMARY line. Runs one at a time, so the machine's memory is not the limit.
"""
import copy
import json
import pathlib
import re
import subprocess

HERE = pathlib.Path("examples/community/babyhex7-liquidity-gated-book-pressure")
OUT = pathlib.Path("reports-lgbp/oos-controls")
CLI = ["dotnet", "src/Bytex.Cli/bin/Release/net10.0/bytex.dll", "--plugins", "./data-lgbp/plugins"]
base = json.loads((HERE / "backtest.json").read_text())


def variant(name, payload=None, balance=None, fee=None):
    run = copy.deepcopy(base)
    run["engine"]["runId"] = f"oos-{name}"
    run["outputDirectory"] = str(OUT)
    run["strategies"][0]["payload"].update(payload or {})
    if balance is not None:
        run["venues"][0]["startingBalances"] = [f"{balance} USDT"]
    if fee is not None:
        run["venues"][0]["feeModel"] = {"kind": "percent", "rate": fee}
    return name, run


VARIANTS = [
    variant("naive", {"execution": "naive"}),
    variant("no-depth-gate", {"depthQualityRatio": 0}),
    variant("no-pressure", {"pressureThreshold": -1}),
    variant("long-only", {"allowShort": False}),
    variant("fee-0.075pct", fee=0.00075),
    variant("1m-gated", balance=1_000_000),
    variant("1m-naive", {"execution": "naive"}, balance=1_000_000),
    variant("5m-gated", balance=5_000_000),
    variant("5m-naive", {"execution": "naive"}, balance=5_000_000),
]

OUT.mkdir(parents=True, exist_ok=True)
rows = []
for name, run in VARIANTS:
    config = OUT / f"{name}.json"
    config.write_text(json.dumps(run, indent=2) + "\n")
    log = OUT / f"{name}.log"
    with log.open("w") as f:
        subprocess.run([*CLI, "backtest", "--config", str(config)], stdout=f, stderr=subprocess.STDOUT, check=True)
    result = json.loads((OUT / run["engine"]["runId"] / "result.json").read_text())
    usdt = next(c for c in result["currencies"] if c["currency"] == "USDT")
    summary = dict(re.findall(r"(\w+)=(\S+)", next(l for l in log.read_text().splitlines() if "SUMMARY" in l).split("SUMMARY", 1)[1]))
    rows.append((name, usdt, result, summary))
    print(f"{name}: net {usdt['totalPnl']:,.2f} USDT", flush=True)

print()
print("| variant | start USDT | trades | net USDT | return % | fees USDT | funding USDT | max DD % | children | entry slip bps | exit slip bps | refused exit liquidity |")
print("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|")
for name, usdt, result, s in rows:
    funding = sum(f["amount"] for f in result.get("funding", []))
    print(f"| {name} | {usdt['startingBalance']:,.0f} | {result['trades']['closedPositions']} | {usdt['totalPnl']:,.2f} "
          f"| {usdt['returnPercent']:.2f} | {usdt['totalCommissions']:,.2f} | {funding:,.2f} | {usdt['maxDrawdownPercent']:.2f} "
          f"| {s['children']} | {s['entrySlippageBps']} | {s['exitSlippageBps']} | {s['refusedExitLiquidity']} |")
