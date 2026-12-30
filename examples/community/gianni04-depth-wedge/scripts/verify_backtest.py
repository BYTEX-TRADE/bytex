#!/usr/bin/env python3
"""Independent auditor of the DepthWedge backtest outputs. Python 3.10+, standard library only.

Run from the repository root, after fetch_data.py:
    python examples/community/gianni04-depth-wedge/scripts/verify_backtest.py [result.json]
        [--second DIR] [--runs DIR] [--log CLI_LOG] [--ledger] [--json OUT]

Exit code 1 if any check fails. Every check is printed; none is skipped silently or adjusted.
--vault is audits a run on the 2023 in-sample days instead of the 2024-2026 out-of-sample days.
"""
import argparse, json, pathlib, re, sys
from decimal import Decimal

sys.dont_write_bytecode = True

from audit_checks import SEC, Checks, audit
from audit_stats import (TIMING_FIELDS, canonical_hash, csv_hash, differences, load_days, load_funding, load_json,
                         statistics)

ROOT = pathlib.Path(__file__).resolve().parents[1]
PREFIX = "depth-wedge-"
RUNS = {  # run id suffix: the only declared difference from 01-baseline (dotted path: value)
    "01-baseline": {},
    "02-ablation-l1-only": {"strategies.0.payload.depthLevels": 1},
    "03-ablation-no-queueshield": {"strategies.0.payload.queueShield": False},
    "04-ablation-taker": {"strategies.0.payload.entryMode": "market"},
    "05-placebo-inverted-book": {"strategies.0.payload.invertSignal": True},
    "06-fee-stress": {"venues.0.fees.mode": "custom", "venues.0.fees.maker": Decimal("0.0003"),
                      "venues.0.fees.taker": Decimal("0.0007")},
}
COUNTERS = re.compile(r"DEPTHWEDGE_SUMMARY (\{.*?\})")


def check_configs(checks, baseline, runs):
    by_id = {r["engine"]["runId"]: r for r in runs}
    names = [PREFIX + n for n in RUNS]
    checks.add("configs", "exactly the six declared runs", [r["engine"]["runId"] for r in runs] == names,
               sorted(by_id))
    first = by_id.get(names[0])
    if first is None:
        checks.add("configs", "backtest.json = run 01 except runId", False, "run 01 missing")
        return
    found = set(differences(baseline, first))
    checks.add("configs", "backtest.json = run 01 except runId", found <= {"engine.runId"}, sorted(found))
    for name, declared in RUNS.items():
        run = by_id.get(PREFIX + name)
        if run is None or name == "01-baseline":
            continue
        found = differences(first, run)
        found.pop("engine.runId", None)
        ok = {k: v[1] for k, v in found.items()} == declared and all(
            type(v[1]) is type(declared[k]) for k, v in found.items())
        checks.add("configs", f"{name} differs only as declared", ok, found)


def context(config, instrument, vault, days, funding):
    venue, payload = config["venues"][0], config["strategies"][0]["payload"]
    fees = venue.get("fees")
    h, m, s = venue["latency"].split(":")
    return {"entry_mode": payload["entryMode"], "ttl_minutes": payload["entryTtlMinutes"],
            "max_entries": payload["maxEntriesPerDay"],
            "latency_ns": (int(h) * 3600 + int(m) * 60 + int(s)) * SEC,
            "maker": Decimal(str(fees["maker"] if fees else instrument["makerFee"])),
            "taker": Decimal(str(fees["taker"] if fees else instrument["takerFee"])),
            "price_increment": Decimal(instrument["priceIncrement"]),
            "size_increment": Decimal(instrument["sizeIncrement"]),
            "start": Decimal(venue["startingBalances"][0].split()[0]),
            "vault": vault, "days": set(days), "funding": funding}


def check_log(checks, scope, path, facts, config):
    """The strategy's own counters: the only source of the reason of each cancelled entry."""
    data = pathlib.Path(path).read_bytes()  # Windows PowerShell 5.1 ">" writes UTF-16
    text = data.decode("utf-16" if data[:2] in (b"\xff\xfe", b"\xfe\xff") else "utf-8-sig", "replace")
    lines = COUNTERS.findall(text)
    if not checks.add(scope, "log holds exactly one DEPTHWEDGE_SUMMARY", len(lines) == 1, f"{len(lines)} lines"):
        return None
    c = json.loads(lines[0])
    cancels = c["ToxicCancels"] + c["OffLadderCancels"] + c["TtlCancels"] + c["ReversedCancels"]
    mine = facts["cancelledEntries"]
    problems = [f"{k}: log {c[k]}, result {v}" for k, v in (
        ("Fills", facts["fills"]), ("EntriesFilled", facts["roundTrips"]),
        ("EntriesSubmitted", mine["submitted"])) if c[k] != v]
    if c["Rejected"]:
        problems.append(f"{c['Rejected']} rejected orders")
    if not config["strategies"][0]["payload"]["queueShield"] and c["ToxicCancels"]:
        problems.append("toxic cancels although queueShield is off")
    if c["Repegs"] > c["OffLadderCancels"]:
        problems.append(f"{c['Repegs']} re-pegs, {c['OffLadderCancels']} off-ladder cancels")
    checks.none(scope, "log counters agree with result.json", problems)
    return {**c, "cancelsWithAReason": cancels, "cancelledEntriesInResult": mine["cancelled"]}


def check_determinism(checks, first, second):
    second = pathlib.Path(second)
    other = second if second.is_file() else second / "result.json"
    if not (first.is_file() and other.is_file()):
        for name in ("canonical result.json identical", "CSV files identical"):
            checks.add("determinism", name, False, f"missing {first} or {other}")
        return None
    a, b = (canonical_hash(p, TIMING_FIELDS) for p in (first, other))
    checks.add("determinism", "canonical result.json identical", a == b, f"{a} vs {b}")
    (ha, na), (hb, nb) = csv_hash(first.parent), csv_hash(other.parent)
    checks.add("determinism", "CSV files identical", ha == hb and na == nb and na > 0,
               f"{na} files {ha} vs {nb} files {hb}")
    return {"resultSha256": [a, b], "csvSha256": [ha, hb]}


def show_ledger(ledger):
    print(f"Trial ledger: {ledger['trials']} trials, {ledger['trialsWithSharpe']} with a daily Sharpe, variance "
          f"{ledger['sharpeDailyVariance']}, range {ledger['sharpeDailyMin']} .. {ledger['sharpeDailyMax']}")
    for row in ledger["counts"]:
        print(f"  {row['family']:18} {row['stage']:11} {row['trials']}")


def show(report, checks):
    for name, run in report["runs"].items():
        print(f"\n== {name}\n" + json.dumps(run["facts"], default=str))
        if run.get("statistics"):
            table = run["statistics"]["years"]
            columns = list(table["total"])
            print(f"{'':20}" + "".join(f"{y:>16}" for y in table))
            for column in columns:
                cells = (table[y][column] for y in table)
                print(f"{column:20}" + "".join(
                    f"{c:16.4f}" if isinstance(c, float) else f"{str(c):>16}" for c in cells))
            print("Sharpe rows above: daily return on running equity, annualised. The Deflated Sharpe below uses the "
                  "daily Sharpe of USDT PnL, not annualised, as the trial ledger does.")
            print("Deflated Sharpe: " + json.dumps(run["statistics"]["deflatedSharpe"]))
            print(f"Secondary Deflated Sharpe (variance 1/(T-1)): {run['statistics']['deflatedSharpeSamplingVariance']}")
        if run.get("log"):
            print("Strategy counters: " + json.dumps(run["log"]))
    for key in ("sha256", "determinism"):
        if report.get(key):
            print(f"\n{key}: {json.dumps(report[key])}")
    print()
    for scope, name, ok, detail in checks.results:
        print(f"{'PASS' if ok else 'FAIL'}  [{scope}] {name}" + ("" if ok else f"  -- {detail}"))
    verdict = "FAIL" if checks.failed else "PASS"
    print(f"\n{verdict}: {len(checks.results) - len(checks.failed)} passed, {len(checks.failed)} failed")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("result", nargs="?", type=pathlib.Path, default=ROOT / "result.json")
    parser.add_argument("--second", help="report folder (or result.json) of a second run of the same configuration")
    parser.add_argument("--runs", type=pathlib.Path, help="folder holding <runId>/result.json of the six runs")
    parser.add_argument("--log", help="CLI log of the audited run, for the strategy counters")
    parser.add_argument("--ledger", action="store_true", help="print the trial ledger summary")
    parser.add_argument("--json", dest="json_out", type=pathlib.Path)
    parser.add_argument("--vault", choices=["oos", "is"], default="oos")
    parser.add_argument("--data-dir", type=pathlib.Path, default=pathlib.Path("data/l2"))
    args = parser.parse_args(argv)

    checks = Checks()
    report = {"runs": {}, "sha256": {}}
    baseline = load_json(ROOT / "backtest.json")
    configs = load_json(ROOT / "configs" / "falsification-runs.json")
    ledger = load_json(ROOT / "configs" / "trial-ledger.json")
    instrument = load_json(ROOT / "instrument.json")
    if args.ledger:
        show_ledger(ledger)
    check_configs(checks, baseline, configs)
    by_id = {r["engine"]["runId"]: r for r in [baseline, *configs]}

    days = load_days(args.data_dir / "agg" / args.vault)
    expected = 12 if args.vault == "is" else 36
    checks.add("data", "every sample day has a book aggregate", len(days) == expected,
               f"{len(days)} of {expected}")
    funding = {}
    try:
        funding = load_funding(args.data_dir / f"funding_{args.vault}.csv")
    except OSError as error:
        checks.add("data", "funding rates readable", False, error)
    checks.add("data", "three funding rates per sample day", len(funding) == 3 * expected, len(funding))

    def one(path, scope, wanted_id=None):
        if not checks.add(scope, "result.json present", path.is_file(), path):
            return
        result = load_json(path)
        run_id = result.get("runId")
        config = by_id.get(run_id)
        if not checks.add(scope, "runId is a declared run", config is not None
                          and (wanted_id is None or run_id == wanted_id), run_id):
            return
        report["sha256"][scope] = canonical_hash(path, TIMING_FIELDS)
        audited = audit(checks, scope, result, context(config, instrument, args.vault, days, funding))
        if audited is None:
            return
        trips, facts = audited
        entry = report["runs"][scope] = {"facts": facts}
        try:
            entry["statistics"] = statistics(result, trips, days, context(
                config, instrument, args.vault, days, funding)["start"], ledger)
        except Exception as error:  # noqa: BLE001
            checks.add(scope, "statistics computed", False, f"{type(error).__name__}: {error}")
        return entry, facts, config

    main_run = one(args.result, "result")
    if args.log and main_run:
        main_run[0]["log"] = check_log(checks, "result", args.log, main_run[1], main_run[2])
    if args.second:
        report["determinism"] = check_determinism(checks, args.result, args.second)
    if args.runs:
        for name in RUNS:
            one(args.runs / (PREFIX + name) / "result.json", name, PREFIX + name)
        first = args.runs / (PREFIX + "01-baseline") / "result.json"
        if first.is_file() and args.result.is_file():
            same = canonical_hash(first, (*TIMING_FIELDS, "runId")) == \
                canonical_hash(args.result, (*TIMING_FIELDS, "runId"))
            checks.add("runs", "audited result = run 01 (runId ignored)", same)

    show(report, checks)
    if args.json_out:
        report["checks"] = [dict(zip(("scope", "check", "pass", "detail"), r)) for r in checks.results]
        report["passed"], report["failed"] = len(checks.results) - len(checks.failed), len(checks.failed)
        args.json_out.write_text(json.dumps(report, indent=2, default=str) + "\n", encoding="utf-8")
    return 1 if checks.failed else 0


if __name__ == "__main__":
    sys.exit(main())
