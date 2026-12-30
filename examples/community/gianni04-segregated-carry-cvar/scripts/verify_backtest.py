#!/usr/bin/env python3
"""Independent audit of the segregated-carry runs. Python 3.10+, standard library only.

usage: verify_backtest.py <run dir>... [--determinism DIR DIR] [--csv DIR]... [--ledger FILE]
                          [--cash DGS3MO.csv] [--json OUT] [--markdown OUT]

A run dir holds config.json and the CLI reports (scripts/run_all.sh makes them). Exit code 1 if an accounting check
fails; statistical results (VaR tests, DSR) are reported and never change the exit code.

The ex-post risk review (audit_cro_*.py, designed after the out-of-sample window had been seen) goes under
report["cro"]. A missing --cash file, --csv data or run 02/03 is recorded there as "not computed" with the reason.
--cash is optional: FRED DGS3MO as downloaded (see run_all.sh). The stress module runs in a second process.
"""
import argparse, importlib, json, pathlib, sys
from concurrent.futures import ProcessPoolExecutor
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


CRO_MODULES = ("corr", "factors", "basel", "stress")
CRO_WORKER = ("stress",)  # the slow module goes to the second process
CRO_RUNS = ("01", "02", "03")


def cro_group(names, folders, csv, cash_path):
    """{module: result} for some CRO modules. Takes paths only, so that it can run in a spawned process."""
    out = {}
    for name in names:
        try:
            module = importlib.import_module("audit_cro_" + name)
            runs = {r.run_id[:2]: r for r in (Run(f) for f in folders) if r.run_id[:2] in CRO_RUNS}
            if "01" not in runs:
                out[name] = {"computed": False, "reason": "not computed: run 01 missing"}
                continue
            data = load_data(csv, runs["01"])
            cash = None
            if cash_path and pathlib.Path(cash_path).is_file():
                cash = importlib.import_module("audit_cro_factors").load_cash(cash_path)
            extra = {"csv": [pathlib.Path(f) for f in csv] or None} if name == "stress" else {}
            out[name] = module.analyse(runs, data, cash, **extra)
        except Exception as error:  # a diagnostic never changes the exit code of the accounting audit
            out[name] = {"computed": False, "reason": f"not computed: {type(error).__name__}: {error}"}
            print(f"CRO {name} {out[name]['reason']}", file=sys.stderr)
    return out


def cro_missing(runs, csv, cash_path):
    """{input: reason} for everything the CRO layer has to do without."""
    missing = {}
    if not cash_path:
        missing["cash"] = "not computed: no --cash file, so no result in excess of cash"
    elif not pathlib.Path(cash_path).is_file():
        missing["cash"] = f"not computed: cash file {pathlib.Path(cash_path).name} not found"
    if not csv:
        missing["price data"] = "not computed: no --csv data"
    present = {r.run_id[:2] for r in runs}
    for number, lost in (("01", "every CRO module"), ("02", "liquidation fees, run 02 factors and reverse stress"),
                         ("03", "run 03 factors and the venue default probability")):
        if number not in present:
            missing["run " + number] = f"not computed: run {number} missing ({lost})"
    return missing


def cro_notice(cro):
    """One clause naming everything of the risk review that failed or was not computed; empty when nothing was."""
    lost = [f"{name} ({reason})" for name, reason in cro["not_computed"].items()]
    for name in CRO_MODULES:
        result = cro.get(name, {"reason": "absent"})
        partial = [result.get(k) for k in ("reason", "stopped", "price_based_sections", "reverse_stress", "shortfall")]
        partial = [p for p in partial if isinstance(p, str)]
        if result.get("factors") == "not computed":
            partial.append("factor regressions not computed: no price data")
        if partial:
            lost.append(f"{name} ({'; '.join(partial)})")
    return "CRO not computed: " + ", ".join(lost) if lost else ""


def cro_start(folders, csv, cash_path):
    """Starts the second process; (pool, future), or (None, None) where processes are not available."""
    try:
        pool = ProcessPoolExecutor(max_workers=1)
        return pool, pool.submit(cro_group, CRO_WORKER, folders, csv, cash_path)
    except (OSError, ImportError, RuntimeError):
        return None, None


def cro_finish(pool, future, runs, folders, csv, cash_path):
    """The CRO section: other modules in this process, the worker's result, serial fallback if the pool failed."""
    done = cro_group([n for n in CRO_MODULES if n not in CRO_WORKER], folders, csv, cash_path)
    try:
        done.update(future.result())
    except Exception:  # no second process or a broken one: same work, in this process
        done.update(cro_group(CRO_WORKER, folders, csv, cash_path))
    if pool:
        pool.shutdown()
    return {"ex_post": "designed after the out-of-sample window had been seen; not pre-registered",
            "not_computed": cro_missing(runs, csv, cash_path), **{n: done[n] for n in CRO_MODULES}}


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("runs", nargs="+")
    p.add_argument("--determinism", nargs=2, metavar="DIR")
    p.add_argument("--csv", action="append", default=[])
    p.add_argument("--cash")
    p.add_argument("--ledger", default=ROOT / "configs" / "trial-ledger.json")
    p.add_argument("--json")
    p.add_argument("--markdown")
    a = p.parse_args()

    checks = Checks()
    pool, future = cro_start(a.runs, a.csv, a.cash)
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
    report["cro"] = cro_finish(pool, future, runs, a.runs, a.csv, a.cash)

    if a.json:
        pathlib.Path(a.json).write_text(json.dumps(report, indent=1, default=plain) + "\n", encoding="utf-8")
    text = markdown(report)
    if a.markdown:
        pathlib.Path(a.markdown).write_text(text, encoding="utf-8")
    print(text)
    notice = cro_notice(report["cro"])
    print(f"{len(checks.rows)} checks, {len(checks.failed)} failed" + (f"; {notice}" if notice else ""))
    return 1 if checks.failed else 0


if __name__ == "__main__":
    sys.exit(main())
