"""Markdown rendering of the audit report."""


def fmt(value, digits=4):
    if value is None:
        return "n/a"
    if isinstance(value, float):
        return f"{value:.{digits}f}"
    return str(value)


def table(header, rows):
    lines = ["| " + " | ".join(header) + " |", "|" + "---|" * len(header)]
    lines += ["| " + " | ".join(str(c) for c in row) + " |" for row in rows]
    return "\n".join(lines) + "\n"


def cro_section(cro):
    """Tables of the ex-post risk review; each module renders its own result."""
    import importlib  # here: the audit_cro_* modules import fmt and table from this file

    out = [f"# Risk review (ex-post): {cro['ex_post']}\n"]
    out += [f"- {name}: {reason}" for name, reason in cro["not_computed"].items()]
    for name, result in cro.items():
        if name in ("ex_post", "not_computed"):
            continue
        if "reason" in result:
            out.append(f"## {name}: {result['reason']}\n")
        else:
            out.append(importlib.import_module("audit_cro_" + name).markdown(result))
    return "\n".join(out) + "\n"


def markdown(report):
    out = ["# Verification summary\n", "## Accounting and attribution (USDT)\n"]
    keys = ["gross_funding", "basis_price_pnl", "spot_exchange_fees", "perp_exchange_fees", "slippage", "net_pnl"]
    out.append(table(["run", *keys, "residual"],
                     [[run, *(f"{e['attribution'][k]:.2f}" for k in keys), f"{e['residual']:f}"]
                      for run, e in report["runs"].items()]))
    out.append("## Exposure and order outcomes\n")
    out.append(table(["run", "max unmatched coins / hours", "liquidations", "denied", "rejected", "expired", "fills"],
                     [[run, "; ".join(f"{c} {v['max_unmatched_coins']} / {v['max_hours']}h"
                                      for c, v in e["exposure"]["per_asset"].items()),
                       *(e["exposure"][k] for k in ("liquidations", "denied", "rejected", "expired", "fills"))]
                      for run, e in report["runs"].items()]))
    out.append("## VaR backtest (static = primary, actual = secondary)\n")
    rows = []
    for run, e in report["runs"].items():
        v = e["var"]
        for name in ("static95", "static99", "actual95", "actual99"):
            c = v[name]
            pof, ind, cc = c["pof"], c["ind"], c["cc"]
            rows.append([run, name, *((pof["n"], pof["exceedances"], fmt(pof["expected"], 1), fmt(pof["lr"], 2), fmt(pof["p"]))
                                      if pof else ("0",) + ("n/a",) * 4),
                         fmt(ind["lr"], 2) if ind else "n/a",
                         (fmt(ind["p"]) + ("" if ind["informative"] else " (uninformative)")) if ind else "n/a",
                         fmt(cc["lr"], 2) if cc else "n/a", fmt(cc["p"]) if cc else "n/a"])
    out.append(table(["run", "series", "n", "exc", "expected", "LR_POF", "p", "LR_IND", "p", "LR_CC", "p"], rows))
    out.append("Excluded days and ES99 severity (mean loss on exceedance / mean CVaR99):\n")
    out.append(table(["run", "flat", "no next row", "static", "actual"],
                     [[run, e["var"]["days_flat_excluded"], e["var"]["days_without_next_row_excluded"],
                       fmt(e["var"]["es99_static"]["ratio"], 2), fmt(e["var"]["es99_actual"]["ratio"], 2)]
                      for run, e in report["runs"].items()]))
    out.append("ES95: " + next(iter(report["runs"].values()))["var"]["es95"] + ".\n")
    perf = report["performance"]
    out.append(f"## Performance of run 01 (benchmarks {perf['benchmark_sampling']}, strategy drawdown hourly)\n")
    cols = ["net_return", "cagr", "max_dd", "calmar", "sharpe_252", "sharpe_365", "sortino_252", "sortino_365", "days"]
    out.append(table(["book", "period", *cols],
                     [[book, period, *(fmt(s[c], 3) for c in cols)]
                      for book, periods in perf["books"].items() for period, s in periods.items()]))
    d = report["deflated_sharpe"]
    out.append("## Deflated Sharpe Ratio\n")
    out.append(table(list(d), [[fmt(v, 5) for v in d.values()]]))
    if "custody" in report:
        c = report["custody"]
        out.append("## Custody haircut (03 minus 01)\n")
        out.append(f"bps/yr of starting equity: {c['haircut_bps_per_year_of_equity']:.1f}; bps/yr of average notional "
                   f"(crude stand-in for identical notional; timing of the two books differs): {c['haircut_bps_per_year_at_identical_notional']:.1f}; average notional "
                   f"{c['segregated']['average_notional']:.0f} segregated, {c['unified']['average_notional']:.0f} unified.\n")
    if "false_liquidation" in report:
        f = report["false_liquidation"]
        out.append(f"Run 03 false-liquidation bound: max one-bar move {fmt(f['max_one_bar_move'])}, tightest bound "
                   f"equity/notional - MMR {fmt(f['min_bound'])}, violations {f['violation_count']} "
                   f"in {f['hours_held']} held hours.\n")
    if "ablation_01_vs_02" in report:
        t = report["ablation_01_vs_02"]
        out.append("## Run 01 vs 02\n")
        out.append(table(["run", *t["01"]], [[run, *(fmt(v) for v in row.values())] for run, row in t.items()]))
    if "determinism" in report:
        out.append("## Determinism\n")
        out.append(f"sha256 {report['determinism']['sha256']}; fields removed from result.json: "
                   f"{', '.join(report['determinism']['result_fields_removed'])}.\n")
    if "cro" in report:
        out.append(cro_section(report["cro"]))
    failed = [c for c in report["checks"] if not c["ok"]]
    out.append(f"## Checks: {len(report['checks'])} run, {len(failed)} failed\n")
    out += [f"- FAIL {c['scope']}: {c['check']} ({c['detail']})\n" for c in failed]
    return "\n".join(out)
