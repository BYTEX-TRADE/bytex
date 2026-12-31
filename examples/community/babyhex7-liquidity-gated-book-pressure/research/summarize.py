#!/usr/bin/env python3
"""Prints a markdown table from the engine's own result.json files.

    python3 examples/community/babyhex7-liquidity-gated-book-pressure/research/summarize.py \
        examples/community/babyhex7-liquidity-gated-book-pressure/research/insample-grid.json ./reports-lgbp/insample

Run i of a batch is the i-th parameter set of the batch file (the engine expands them in order, run id -00i).
Gross PnL is net PnL plus commissions, so it reads as "before fees" (funding, where charged, stays in it).
"variant" lists any value a set changes besides the four grid axes (the ablations).
"""
import json
import pathlib
import sys

batch = json.loads(pathlib.Path(sys.argv[1]).read_text())
reports = pathlib.Path(sys.argv[2])
run_id = batch["run"]["engine"]["runId"]
sets = batch["parameterSets"]

AXES = ("breakoutMinutes", "pressureThreshold", "targetR", "depthQualityRatio")
print("| # | breakout min | pressure | target R | depth ratio | variant | trades (L/S) | win % | net USDT | fees USDT "
      "| funding USDT | gross USDT | max DD % |")
print("|---:|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|")
for i, s in enumerate(sets):
    path = reports / f"{run_id}-{i:03d}" / "result.json"
    if not path.exists():
        continue
    r = json.loads(path.read_text())
    usdt = next(c for c in r["currencies"] if c["currency"] == "USDT")
    t = r["trades"]
    v = s["values"]
    net = usdt["totalPnl"]
    fees = usdt["totalCommissions"]
    funding = sum(f["amount"] for f in r.get("funding", []))
    variant = ", ".join(f"{k}={x}" for k, x in v.items() if k not in AXES) or "-"
    print(f"| {i} | {v['breakoutMinutes']} | {v['pressureThreshold']} | {v['targetR']} | {v['depthQualityRatio']} "
          f"| {variant} | {t['closedPositions']} ({t.get('longPositions', 0)}/{t.get('shortPositions', 0)}) "
          f"| {100 * t['winRate']:.1f} | {net:,.2f} | {fees:,.2f} | {funding:,.2f} | {net + fees:,.2f} "
          f"| {usdt['maxDrawdownPercent']:.2f} |")
