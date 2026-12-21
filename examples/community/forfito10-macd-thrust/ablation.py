#!/usr/bin/env python3
"""Reproduce the 2x2 ablation table in README.md.

Generates four strategy/backtest variants (adxMin 20/25 x stopAtr 1.5/2.5,
all other parameters locked at the shipped values), runs each through the
Bytex CLI, and prints PnL %, positions, win %, profit factor and max
drawdown % from the resulting result.json files.

Usage (from the repository root, after building the catalog as in README.md):

    python3 examples/community/forfito10-macd-thrust/ablation.py

Requires the catalog at ./catalog and the CLI built (dotnet build src/Bytex.Cli).
"""

import json
import subprocess
import sys
from decimal import Decimal
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
WORK = ROOT / "ablation-runs"
CELLS = [(20, "1.5"), (20, "2.5"), (25, "1.5"), (25, "2.5")]


def main() -> int:
    base_strategy = json.loads((HERE / "strategy.json").read_text())
    base_config = json.loads((HERE / "backtest.json").read_text())
    WORK.mkdir(exist_ok=True)

    rows = []
    for adx, stop in CELLS:
        strategy = json.loads(json.dumps(base_strategy))
        for param in strategy["parameters"]:
            if param["name"] == "adxMin":
                param["value"] = str(adx)
            if param["name"] == "stopAtr":
                param["value"] = stop
        strategy_path = WORK / f"strategy-adx{adx}-stop{stop}.json"
        strategy_path.write_text(json.dumps(strategy, indent=2))

        config = json.loads(json.dumps(base_config))
        run_id = f"ablation-adx{adx}-stop{stop}"
        config["engine"]["runId"] = run_id
        config["strategies"][0]["payload"]["documentPath"] = str(strategy_path)
        config["outputDirectory"] = str(WORK / "reports")
        config_path = WORK / f"config-adx{adx}-stop{stop}.json"
        config_path.write_text(json.dumps(config, indent=2))

        subprocess.run(
            [
                "dotnet", "run", "--no-build", "--project", "src/Bytex.Cli", "--",
                "backtest", "--config", str(config_path), "--output", str(WORK / "reports"),
            ],
            cwd=ROOT, check=True, capture_output=True, text=True,
        )

        result = json.loads(
            (WORK / "reports" / run_id / "result.json").read_text(),
            parse_float=Decimal,
        )
        usdt = next(c for c in result["currencies"] if c["currency"] == "USDT")
        positions = result["positions"]
        wins = sum(
            1
            for p in positions
            if Decimal(str(p["realizedPnl"]).split()[0]) > 0
        )
        rows.append(
            (adx, stop, usdt["returnPercent"], len(positions),
             100 * wins / len(positions), usdt["profitFactor"], usdt["maxDrawdownPercent"])
        )

    print("| adxMin | stopAtr | PnL % | Positions | Win % | Profit factor | Max DD % |")
    print("|---|---|---|---|---|---|---|")
    for adx, stop, pnl, n, win, pf, dd in rows:
        print(f"| {adx} | {stop} | {pnl:+.2f} | {n} | {win:.1f} | {pf:.2f} | {dd:.2f} |")
    return 0


if __name__ == "__main__":
    sys.exit(main())
