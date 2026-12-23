#!/usr/bin/env python3
"""Run the funding-spread parameter study through the engine's batch runner.

The batch configuration is generated in a temporary file rather than committed:
extra hand-written JSON under examples/ is currently parsed by the engine's
shipped-example tests as example input. The CSVs produced here are the
compact, reviewable record of the runs: sensitivity.csv crosses the entry threshold
and holding period, stop_sensitivity.csv varies only the pair stop.
"""

from __future__ import annotations

import argparse
import csv
import json
import os
import shutil
import subprocess
import sys
import tempfile
from collections import defaultdict
from decimal import Decimal
from pathlib import Path

TOOLS_DIR = Path(__file__).resolve().parent
STRATEGY_DIR = TOOLS_DIR.parent
REPO_ROOT = STRATEGY_DIR.parents[2]
RESULT_NAME = "funding-spread-study"

THRESHOLDS = ["0.01", "0.0125", "0.015", "0.0175", "0.02"]
HOLD_BARS = ["12", "18", "24", "30"]
PAIR_STOPS = ["2", "3", "4", "5", "6", "8", "10"]
GRID_SWEEPS = {"entrySpreadPct": THRESHOLDS, "holdBars": HOLD_BARS}
STOP_SWEEPS = {"pairStopPct": PAIR_STOPS}
PERIODS = [
    {
        "start": "2024-01-01T00:00:00Z",
        "end": "2025-12-31T20:00:00Z",
        "label": "train-2024-2025",
    },
    {
        "start": "2026-01-01T00:00:00Z",
        "end": "2026-12-01T00:00:00Z",
        "label": "validation-2026",
    },
    {
        "start": "2024-01-01T00:00:00Z",
        "end": "2026-12-01T00:00:00Z",
        "label": "full-sample",
    },
]

FIELDS = [
    "period",
    "entrySpreadPct",
    "holdBars",
    "pairStopPct",
    "pairs",
    "pairWinners",
    "stoppedPairs",
    "worstPairPnl",
    "openLegs",
    "endingBalance",
    "economicEquity",
    "accountReturnPct",
    "positionPnl",
    "funding",
    "commissions",
    "maxDrawdownPercent",
    "profitFactor",
    "runId",
]



def parse_parameter_text(text: str) -> dict[str, str]:
    values: dict[str, str] = {}
    for part in text.split(";"):
        if "=" not in part:
            continue
        key, value = part.strip().split("=", 1)
        values[key.rsplit(".", 1)[-1]] = value
    return values


def summarize_result(path: Path) -> dict[str, str]:
    result = json.loads(path.read_text())
    currency = next(item for item in result["currencies"] if item["currency"] == "USDT")

    grouped: dict[int, list[dict]] = defaultdict(list)
    for position in result["positions"]:
        grouped[position["tsOpened"]].append(position)

    def leg_pnl(leg: dict) -> Decimal:
        realized = Decimal(leg["realizedPnl"].split()[0])
        unrealized = Decimal(leg.get("unrealizedPnl", "0 ").split()[0])
        return realized + unrealized

    pair_pnls = [sum(leg_pnl(leg) for leg in legs) for legs in grouped.values()]
    ending = Decimal(str(currency["endingBalance"]))
    starting = Decimal(str(currency["startingBalance"]))
    position_pnl = Decimal(str(currency["totalPnl"]))
    funding = sum(Decimal(str(item["amount"])) for item in result["funding"])
    unrealized = Decimal(str(currency.get("unrealizedPnl", "0")))
    # The ending balance is cash and already includes received/paid funding on every engine
    # version. Adding only open-position mark-to-market values a window that ends mid-trade the
    # same way regardless of whether the engine folds funding into its totalPnl statistic, so this
    # number does not change if the study is rerun on a newer engine.
    economic_equity = ending + unrealized

    return {
        "pairs": str(len(grouped)),
        "pairWinners": str(sum(1 for pnl in pair_pnls if pnl > 0)),
        "stoppedPairs": str(sum(1 for legs in grouped.values() if legs[0].get("exitReason") == "close")),
        "worstPairPnl": format(min(pair_pnls), "f"),
        "openLegs": str(sum(1 for position in result["positions"] if position["side"] != "flat")),
        "endingBalance": format(ending, "f"),
        "economicEquity": format(economic_equity, "f"),
        "accountReturnPct": format((economic_equity - starting) / starting * Decimal(100), "f"),
        "positionPnl": format(Decimal(str(currency["totalPnl"])), "f"),
        "funding": format(funding, "f"),
        "commissions": format(Decimal(str(currency["totalCommissions"])), "f"),
        "maxDrawdownPercent": format(Decimal(str(currency["maxDrawdownPercent"])), "f"),
        "profitFactor": format(Decimal(str(currency["profitFactor"])), "f"),
    }


def run_study(args: argparse.Namespace, sweeps: dict[str, list[str]]) -> list[dict[str, str]]:
    catalog = STRATEGY_DIR / "catalog"
    if not catalog.is_dir():
        raise SystemExit(
            f"catalog not found at {catalog}; run tools/prepare_catalog.py first"
        )

    base = json.loads((STRATEGY_DIR / "backtest.json").read_text())
    base["engine"]["runId"] = RESULT_NAME
    document = json.loads((STRATEGY_DIR / "strategy.json").read_text())
    defaults = {item["name"]: item["value"] for item in document["parameters"]}
    base.pop("outputDirectory", None)

    batch = {
        "run": base,
        "periods": PERIODS,
        "sweeps": [
            {"path": f"parameterOverrides.{name}", "values": values} for name, values in sweeps.items()
        ],
        "maxParallel": args.max_parallel,
        "reportName": RESULT_NAME,
        "stopOnFailure": True,
    }

    temporary = tempfile.TemporaryDirectory(prefix="funding-spread-study-")
    work = Path(temporary.name)
    if args.keep_reports:
        work = Path(args.keep_reports).resolve()
        shutil.rmtree(work, ignore_errors=True)
        work.mkdir(parents=True)
        temporary = None

    try:
        config_path = work / "batch.generated.json"
        reports = work / "reports"
        config_path.write_text(json.dumps(batch, indent=2) + "\n")

        env = os.environ.copy()
        env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
        env["DOTNET_NOLOGO"] = "1"
        command = [
            args.dotnet,
            "run",
            "--project",
            "src/Bytex.Cli",
            "--",
            "backtest",
            "--config",
            str(config_path),
            "--output",
            str(reports),
        ]
        completed = subprocess.run(
            command,
            cwd=REPO_ROOT,
            env=env,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
            timeout=args.timeout,
        )
        (work / "backtest.log").write_text(completed.stdout)
        if completed.returncode != 0:
            raise SystemExit(
                "parameter-study backtest failed; last output follows\n"
                + completed.stdout[-4000:]
            )

        batch_csv = reports / f"{RESULT_NAME}_USDT.csv"
        if not batch_csv.is_file():
            raise SystemExit(f"batch summary was not written at {batch_csv}")

        rows: list[dict[str, str]] = []
        with batch_csv.open(newline="") as handle:
            for batch_row in csv.DictReader(handle):
                if batch_row["Failure"]:
                    raise SystemExit(
                        f"batch run {batch_row['RunId']} failed: {batch_row['Failure']}"
                    )
                parameters = {**defaults, **parse_parameter_text(batch_row["Parameters"])}
                result_path = reports / batch_row["RunId"] / "result.json"
                summary = summarize_result(result_path)
                rows.append(
                    {
                        "period": batch_row["Period"],
                        "entrySpreadPct": parameters["entrySpreadPct"],
                        "holdBars": parameters["holdBars"],
                        "pairStopPct": parameters["pairStopPct"],
                        "runId": batch_row["RunId"],
                        **summary,
                    }
                )

        period_order = {period["label"]: index for index, period in enumerate(PERIODS)}
        rows.sort(
            key=lambda row: (
                period_order[row["period"]],
                Decimal(row["entrySpreadPct"]),
                int(row["holdBars"]),
                Decimal(row["pairStopPct"]),
            )
        )
        return rows
    finally:
        if temporary is not None:
            temporary.cleanup()


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--output-dir",
        type=Path,
        default=STRATEGY_DIR,
        help="directory for sensitivity.csv and stop_sensitivity.csv (default: beside the strategy)",
    )
    parser.add_argument("--max-parallel", type=int, default=4)
    parser.add_argument("--timeout", type=int, default=900, help="batch timeout in seconds")
    parser.add_argument(
        "--keep-reports",
        type=Path,
        help="directory in which to keep the generated batch config and all engine reports",
    )
    parser.add_argument("--dotnet", default=shutil.which("dotnet") or "dotnet")
    args = parser.parse_args()

    args.output_dir.mkdir(parents=True, exist_ok=True)
    keep_reports = args.keep_reports
    for name, sweeps in (("sensitivity", GRID_SWEEPS), ("stop_sensitivity", STOP_SWEEPS)):
        args.keep_reports = keep_reports / name if keep_reports else None
        rows = run_study(args, sweeps)
        expected = len(PERIODS)
        for values in sweeps.values():
            expected *= len(values)
        if len(rows) != expected:
            raise SystemExit(f"expected {expected} {name} rows, got {len(rows)}")

        output = args.output_dir / f"{name}.csv"
        with output.open("w", newline="") as handle:
            writer = csv.DictWriter(handle, fieldnames=FIELDS, lineterminator="\n")
            writer.writeheader()
            writer.writerows(rows)
        print(f"wrote {len(rows)} rows to {output}")
    return 0

if __name__ == "__main__":
    sys.exit(main())
