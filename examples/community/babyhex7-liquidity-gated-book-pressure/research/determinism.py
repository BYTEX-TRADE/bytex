#!/usr/bin/env python3
"""Runs backtest.json twice and checks that the two result.json files agree on everything but wall-clock fields.

    python3 examples/community/babyhex7-liquidity-gated-book-pressure/research/determinism.py

Run from the repository root after prepare-data.sh and the plugin build in README.md.
"""
import hashlib
import json
import pathlib
import subprocess

HERE = pathlib.Path("examples/community/babyhex7-liquidity-gated-book-pressure")
OUT = pathlib.Path("reports-lgbp/determinism")
WALL_CLOCK = {"runStarted", "runFinished", "elapsedSeconds"}

digests = []
for attempt in ("a", "b"):
    run = json.loads((HERE / "backtest.json").read_text())
    run["outputDirectory"] = str(OUT / attempt)
    config = OUT / f"{attempt}.json"
    config.parent.mkdir(parents=True, exist_ok=True)
    config.write_text(json.dumps(run, indent=2))
    subprocess.run(["dotnet", "src/Bytex.Cli/bin/Release/net10.0/bytex.dll", "--plugins", "./data-lgbp/plugins",
                    "backtest", "--config", str(config)], stdout=subprocess.DEVNULL, check=True)
    result = json.loads((OUT / attempt / run["engine"]["runId"] / "result.json").read_text())
    body = json.dumps({k: v for k, v in result.items() if k not in WALL_CLOCK}, sort_keys=True)
    digests.append(hashlib.sha256(body.encode()).hexdigest())
    print(f"run {attempt}: {len(result['fills'])} fills, sha256 without wall-clock fields {digests[-1]}")

print("identical" if digests[0] == digests[1] else "DIFFERENT")
raise SystemExit(0 if digests[0] == digests[1] else 1)
