#!/usr/bin/env python3
"""Independent audit of the segregated-carry runs. Python 3.10+, standard library only.

usage: verify_backtest.py <run dir>... [--determinism DIR DIR] [--csv DIR]... [--ledger FILE]
                          [--json OUT] [--markdown OUT]

A run dir holds config.json and the CLI reports (scripts/run_all.sh makes them). Exit code 1 if an accounting check
fails; statistical results (VaR tests, DSR) are reported and never change the exit code.
"""
import argparse, json, pathlib, sys
from decimal import Decimal

sys.dont_write_bytecode = True

import audit_analysis as an
import audit_stats as st
from audit_accounting import Checks, exposure, reconcile
from audit_io import VOLATILE, Data, Run, replay_hash, window_of
from audit_report import markdown

ROOT = pathlib.Path(__file__).resolve().parents[1]


def plain(value):
    if isinstance(value, Decimal):
        return format(value, "f")
    raise TypeError(type(value))


def load_data(folders, run):
    if not folders:
        return None
    coins = sorted(set(run.assets) | {"BTC", "ETH"})
    return Data(folders, coins, *window_of(run.config))


def find(runs, prefix):
    return next((r for r in runs if r.run_id.startswith(prefix)), None)


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("runs", nargs="+")
    p.add_argument("--determinism", nargs=2, metavar="DIR")
    p.add_argument("--csv", action="append", default=[])
    p.add_argument("--ledger", default=ROOT / "configs" / "trial-ledger.json")
    p.add_argument("--json")
    p.add_argument("--markdown")
    a = p.parse_args()

    checks = Checks()
    runs = [Run(folder) for folder in a.runs]
    data = load_data(a.csv, runs[0])
    report = {"runs": {}}
    for run in runs:
        entry = reconcile(run, data, checks)
        entry["exposure"] = exposure(run)
        entry["var"] = an.var_backtest(run)
        report["runs"][run.run_id] = entry

    if a.determinism:
        first, second = (replay_hash(d) for d in a.determinism)
        checks.add("determinism", "two replays give the same result and logs", first == second, f"{first} {second}")
        report["determinism"] = {"sha256": [first, second], "result_fields_removed": list(VOLATILE),
                                 "also_hashed": ["risk_log.csv", "event_log.csv"]}

    baseline = find(runs, "01-") or runs[0]
    report["performance"] = an.performance(baseline, data)
    ledger = json.loads(pathlib.Path(a.ledger).read_text(encoding="utf-8"))
    sharpes = [float(t["sharpe"]) for t in ledger["trials"]]
    report["deflated_sharpe"] = st.dsr_from_ledger(an.returns_of(baseline), sharpes)
    unified, naive = find(runs, "03-"), find(runs, "02-")
    if unified:
        report["custody"] = an.custody(baseline, unified)
        if data:
            report["false_liquidation"] = an.false_liquidation_bound(unified, data)
            checks.add(unified.run_id, "no one-bar move reaches the false-liquidation bound",
                       report["false_liquidation"]["violation_count"] == 0, report["false_liquidation"])
    if naive:
        report["ablation_01_vs_02"] = an.ablation_table(baseline, naive)
    report["checks"] = checks.rows

    if a.json:
        pathlib.Path(a.json).write_text(json.dumps(report, indent=1, default=plain) + "\n", encoding="utf-8")
    text = markdown(report)
    if a.markdown:
        pathlib.Path(a.markdown).write_text(text, encoding="utf-8")
    print(text)
    print(f"{len(checks.rows)} checks, {len(checks.failed)} failed")
    return 1 if checks.failed else 0


if __name__ == "__main__":
    sys.exit(main())
