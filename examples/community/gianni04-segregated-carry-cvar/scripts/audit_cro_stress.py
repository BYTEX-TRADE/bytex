#!/usr/bin/env python3
"""CRO stress diagnostics: liquidation fee on run 02, hourly reverse stress, counterparty, depeg and bridge delay.

usage: audit_cro_stress.py <run dir>... [--csv DIR]... [--cash FILE]   (--cash is accepted and not used here)

Ex-post, read-only diagnostic. It was designed AFTER the out-of-sample window had been seen. Nothing is tuned and no
variant is dropped for looking bad. Fee rates are assumed scenarios, not a verified Binance tariff.

Definitions. W = perp wallet cash + unrealised PnL at the hour's close; N = short perp notional at that close.
The primary J uses W less a transfer out that leaves before the next bar; J on the gross wallet is shown beside it.
Reverse stress J = instantaneous equal percentage rise of the held perps that leaves W at maintenance:
W - sum(N_i j_i) = MMR sum(N_i (1 + j_i)), so J = (W / N - MMR) / (1 + MMR), and unequal moves liquidate exactly when
their notional-weighted mean exceeds J. Wallet cash is rebuilt from fills, funding, module_charges (direction of each
transfer from event_log) and the starting balance, then reconciled with risk_log and accounts.csv.
"""
import argparse, math, pathlib, statistics, sys
from decimal import Decimal

sys.dont_write_bytecode = True

import audit_analysis as an
import audit_cro_bridge as bridge
from audit_cro_bridge import FEES, PERP_VENUE, fee_scenarios, hourly_book, liquidations, net_pnl, reconcile
from audit_io import HOUR, Data, Run, coin_of, iso, rows, secs, window_of
from audit_report import fmt, table

MMR = an.MMR
HAIRCUT = 0.05  # 1 USDT = 0.95 USD
RECOVERIES = (0.0, 0.2)
CARRY = pathlib.Path(__file__).resolve().parents[4] / "data" / "carry"


def jump(wallet, notional, mmr=MMR):
    return (wallet / notional - mmr) / (1 + mmr)


# ----- 2. reverse stress -----
def worst_jumps(folders, coins):
    """Worst one-hour rise of each perp over all folders: close to close, and previous close to high."""
    out = {}
    data = Data(folders, coins)
    for c in coins:
        bars = data.bars[c, "perp"]
        moves, gaps = {"c2c": [], "pch": []}, 0
        for t, bar in bars.items():
            before = bars.get(t - HOUR)
            if before is None:
                gaps += 1
                continue
            moves["c2c"].append((float(bar[3] / before[3]) - 1, t))
            moves["pch"].append((float(bar[1] / before[3]) - 1, t))
        out[c] = {"bars": len(bars), "bars_without_previous_hour": gaps}
        for name, found in moves.items():
            first, second = sorted(found, reverse=True)[:2]
            out[c][name] = {"move": first[0], "at": iso(first[1]), "next_move": second[0], "next_at": iso(second[1])}
    return out


def jump_series(book, wallet="net"):
    return {t: jump(h[wallet], h["notional"]) for t, h in book.items() if h["notional"] > 0}


def stress_stats(book, worst):
    series = jump_series(book)
    if not series:
        return {"hours": 0}
    values = sorted(series.values())
    low = min(series, key=series.get)
    out = {"hours": len(values), "min": values[0], "min_at": iso(low),
           "p1": values[math.ceil(0.01 * len(values)) - 1], "median": statistics.median(values)}
    gross = jump_series(book, "wallet")
    out["gross_min"], out["gross_min_at"] = min(gross.values()), iso(min(gross, key=gross.get))
    out["hours_net_differs"] = sum(series[t] != gross[t] for t in series)
    for name in ("c2c", "pch"):
        out[name] = {}
        for key, suffix in (("move", ""), ("next_move", "_without_top_bar")):
            common, own = [], []
            for t, j in series.items():
                h = book[t]
                if j < max(worst[c][name][key] for c in h["perps"]):
                    common.append(t)
                if j < sum(n * worst[c][name][key] for c, n in h["perps"].items()) / h["notional"]:
                    own.append(t)
            for label, found in (("common", common), ("own", own)):
                out[name][f"hours_below_{label}{suffix}"] = len(found)
                out[name][f"survives_{label}{suffix}"] = not found
            if not suffix and common:
                out[name].update(first_below=iso(min(common)), last_below=iso(max(common)),
                                 episodes=sum(t - HOUR not in set(common) for t in common))
    return out


def event_check(run, data, book, events):
    """J at the close before each liquidation against the moves of the bar that liquidated."""
    out = []
    for t in sorted({e["t"] for e in events}):
        h = book[t - HOUR]
        moves = {c: float(data.bars[c, "perp"][t][1] / data.bars[c, "perp"][t - HOUR][3]) - 1 for c in h["perps"]}
        parts = {c: h["perps"][c] * moves[c] / h["notional"] for c in moves}
        first = next(c for c in run.assets if c in h["perps"])
        weighted = sum(parts.values())
        j = jump(h["net"], h["notional"])
        out.append({"at": iso(t), "j_before": j, "moves_high": moves, "weighted_all_at_high": weighted,
                    "first_walked": first, "weighted_first_asset_only": parts[first], "passes": j < weighted})
    return out


def bankrupt(run, book, events):
    """Perp cash after each liquidation; a negative value is a loss beyond the wallet."""
    totals = {}
    for r in rows(run.dir / "accounts.csv"):
        if r["AccountId"].startswith(PERP_VENUE) and r["Currency"] == "USDT":
            totals[secs(r["Timestamp"])] = float(r["Total"])
    out = []
    for t in sorted({e["t"] for e in events}):
        here = [e for e in events if e["t"] == t]
        h = book[t - HOUR]
        out.append({"at": iso(t), "wallet_prior_close": h["net"],
                    "equity_logged": here[0]["equity_logged"], "cash_after": totals[t],
                    "deficit": max(0.0, -totals[t])})
    return out


# ----- 3. counterparty and depeg -----
def depeg(equity, spot, notional, entry, haircut=HAIRCUT):
    """USD PnL of 1 USDT = 1 - haircut USD. equity, spot value, short perp value and short entry value in USDT."""
    cash_and_upnl = equity - spot
    cash = cash_and_upnl - (entry - notional)
    adjusting = {"spot_coins": 0.0, "short_perp": -haircut * entry, "cash": -haircut * cash}
    unchanged = {"spot_coins": -haircut * spot, "short_perp": -haircut * (entry - notional), "cash": -haircut * cash}
    for part in (adjusting, unchanged):
        part["total"] = sum(part.values())
    return {"adjusting": adjusting, "unchanged": unchanged, "wallets_only": -haircut * cash_and_upnl}


def exposure_and_depeg(run, book):
    """Hourly from the first risk row: LGD shares, residual spot exposure and the depeg."""
    equity = dict(run.equity)
    lgd, spot_share, loss = [], [], {}
    min_buffer, breaches, held = None, 0, 0
    shift = 1 / (1 - HAIRCUT) - 1
    for t, h in book.items():
        if t not in equity:
            continue
        e = float(equity[t])
        lgd.append(h["wallet"] / e)
        spot_share.append(h["spot"] / e)
        d = depeg(e, h["spot"], h["notional"], h["entry"])
        for name in ("adjusting", "unchanged"):
            for part, value in d[name].items():
                loss.setdefault(f"{name}.{part}", []).append(value)
        loss.setdefault("wallets_only.total", []).append(d["wallets_only"])
        if h["notional"] > 0:
            held += 1
            # perp prices in USDT rise by shift: the wallet loses notional * shift, maintenance scales with price
            after = (h["net"] - h["notional"] * shift) / (h["notional"] * (1 + shift)) - MMR
            min_buffer = after if min_buffer is None else min(min_buffer, after)
            breaches += after < 0
    mean = lambda x: sum(x) / len(x)
    return {"hours": len(lgd), "lgd_seg_mean": mean(lgd), "lgd_seg_max": max(lgd), "lgd_seg_min": min(lgd),
            "spot_over_equity_mean": mean(spot_share), "spot_over_equity_max": max(spot_share),
            "depeg": {k: {"mean": mean(v), "worst": min(v)} for k, v in loss.items()},
            "depeg_min_buffer_adjusting": min_buffer, "depeg_hours_liquidated": breaches, "hours_short": held,
            "perp_rise_in_usdt": shift}


def default_probability(baseline, unified, lgd_seg):
    """Expected-value break-even annual default probability of the single venue, for a risk-neutral desk."""
    custody = an.custody(baseline, unified)
    cagr = {}
    for name, run in (("01", baseline), ("03", unified)):
        days, curve = an.daily_points(run)
        cagr[name] = an.stats_of([t for t, _ in days], [e for _, e in days], [e for _, e in curve])["cagr"]
    spread = cagr["03"] - cagr["01"]
    per_notional = custody["haircut_bps_per_year_at_identical_notional"] / 1e4
    start = float(baseline.start_total)
    notionals = {n: custody[n]["average_notional"] for n in ("segregated", "unified")}
    out = {"cagr_01": cagr["01"], "cagr_03": cagr["03"], "spread": spread, "lgd_seg": lgd_seg,
           "spread_per_notional": per_notional, "average_notional": notionals, "p_star": {}}
    for recovery in RECOVERIES:
        saved = (1 - recovery) * (1 - lgd_seg)
        out["p_star"][f"recovery {recovery:.0%}"] = {
            "cagr_books_as_run": spread / saved,
            "per_notional_over_lgd_unit_flaw": per_notional / saved,
            "equal_notional_01": per_notional * notionals["segregated"] / start / saved,
            "equal_notional_03": per_notional * notionals["unified"] / start / saved,
        }
    return out


# ----- assembly -----
def analyse(runs, data, cash=None, csv=None):
    """runs: {"01": Run, "02": Run, "03": Run} of one window. cash is not used."""
    base, naive, unified = runs.get("01"), runs.get("02"), runs.get("03")
    out = {"liquidation_fee": None, "run_03_reverse_stress": (
        "skipped: unified margin holds the coins as collateral, so an equal rise of spot and perp leaves equity "
        "unchanged and only maintenance grows (J of order equity / (MMR x notional), no information). The risk of "
        "that book is a basis dislocation, covered by audit_analysis.false_liquidation_bound.")}
    events = liquidations(naive) if naive else []
    if base and naive:
        out["liquidation_fee"] = fee_scenarios(events, net_pnl(base), net_pnl(naive))
        out["liquidation_fee"]["detail"] = [{**e, "t": iso(e["t"])} for e in events]
    if data is None:
        out["price_based_sections"] = "not computed: no price data"
        return out
    window = window_of((base or naive).config)
    oos = window[0] >= secs("2023-01-01T00:00:00")
    folders = csv or [CARRY / "csv_is"] + ([CARRY / "csv_oos"] if oos else [])
    history = [CARRY / "csv_is", CARRY / "csv_oos"]
    books = {name: hourly_book(run, data) for name, run in runs.items() if name in ("01", "02")}
    out["reconciliation"] = {name: reconcile(runs[name], book) for name, book in books.items()}
    for name, r in out["reconciliation"].items():
        if max(r["perp_wallet_max_gap"], r["accounts_cash_max_gap"], r["buffer_max_gap"]) > 1e-3:
            out["stopped"] = f"run {name} wallet does not reconcile"
            return out
    if all(f.exists() for f in history):
        coins = (base or naive).assets
        worst = worst_jumps(history, coins)
        out["worst_hourly_jumps"] = worst
        out["reverse_stress"] = {name: stress_stats(book, worst) for name, book in books.items()}
    else:
        out["reverse_stress"] = "not computed: 2021-2026 history needs data/carry/csv_is and csv_oos"
    if naive:
        out["event_check"] = event_check(naive, data, books["02"], events)
        out["bankrupt_wallet"] = bankrupt(naive, books["02"], events)
    if "bankrupt_wallet" in out and out["liquidation_fee"]:
        left = {b["at"]: max(0.0, b["cash_after"]) for b in out["bankrupt_wallet"]}
        for s in out["liquidation_fee"]["scenarios"]:
            hit = {at: sum(e["notional"] for e in events if iso(e["t"]) == at) for at in left}
            paid = sum(min(left[at], s["rate"] * hit[at]) for at in left)
            s["gap_capped_at_cash_left"] = net_pnl(naive) - paid - net_pnl(base)
    if base:
        out["counterparty"] = exposure_and_depeg(base, books["01"])
        if unified:
            out["default_probability"] = default_probability(base, unified, out["counterparty"]["lgd_seg_mean"])
        if all(pathlib.Path(f).exists() for f in folders):
            out["bridge_delay"] = bridge.analyse(base, folders, jump_series(books["01"]))
    return out


def pct(value, digits=3):
    return "n/a" if value is None else f"{100 * value:.{digits}f} %"


def markdown(result):
    out = ["## CRO stress diagnostics (ex-post, designed after OOS was seen)\n"]
    fee = result.get("liquidation_fee")
    if fee:
        out.append("### 1. Liquidation fee on run 02 (assumed rates, not a verified Binance tariff)\n")
        out.append(table(["time", "coin", "qty", "forced fill px", "notional", *(f"fee {pct(r, 2)}" for r in FEES)],
                         [[e["t"], e["coin"], e["qty"], e["fill_px"], f"{e['notional']:.2f}",
                           *(f"{r * e['notional']:.2f}" for r in FEES)] for e in fee["detail"]]))
        out.append(table(["fee rate", "fees", "net 02", "net 01", "02 - 01"],
                         [[pct(s["rate"], 2), f"{s['fee_total']:.2f}", f"{s['net_02']:.2f}", f"{fee['net_01']:.2f}",
                           f"{s['gap_02_minus_01']:+.2f}"] for s in fee["scenarios"]]))
        out.append(f"{fee['positions']} positions in {fee['events']} events, notional "
                   f"{fee['liquidated_notional']:.2f}, "
                   f"break-even rate {pct(fee['breakeven_rate'], 4)}. Static deduction on top of the taker commission: "
                   "the later path is not re-simulated (smaller wallet, smaller sizes).\n")
        if "gap_capped_at_cash_left" in fee["scenarios"][0]:
            capped = [f"{pct(s['rate'], 2)} {s['gap_capped_at_cash_left']:+.2f}" for s in fee["scenarios"]]
            out.append("The full fee exceeds the cash left after close-out (desk tops up). Fee capped at that cash, "
                       f"02 - 01: {', '.join(capped)}.\n")
    if "stopped" in result or "price_based_sections" in result:
        out.append(result.get("stopped") or result["price_based_sections"])
        return "\n".join(out)
    if "reconciliation" not in result:
        return "\n".join(out)
    rec = result["reconciliation"]
    out.append("### Wallet reconstruction against the logs (largest gap)\n")
    out.append(table(["run", *next(iter(rec.values()))],
                     [[n, *(f"{v:.2e}" if isinstance(v, float) else v for v in r.values())] for n, r in rec.items()]))
    out.append("### 2. Hourly reverse stress (J at each close with an open short)\n")
    if isinstance(result["reverse_stress"], str):
        out.append(result["reverse_stress"] + "\n")
    else:
        worst = result["worst_hourly_jumps"]
        out.append(table(["perp 2021-2026", "close to close", "at", "prev close to high", "at", "bars", "no prev"],
                         [[c, pct(w["c2c"]["move"], 2), w["c2c"]["at"], pct(w["pch"]["move"], 2), w["pch"]["at"],
                           w["bars"], w["bars_without_previous_hour"]] for c, w in worst.items()]))
        stats = result["reverse_stress"]
        out.append(table(["run", "hours", "min J", "at", "p1", "median", "min J gross wallet", "at", "hours differing"],
                         [[n, s["hours"], pct(s.get("min"), 2), s.get("min_at"), pct(s.get("p1"), 2),
                           pct(s.get("median"), 2), pct(s.get("gross_min"), 2),
                           s.get("gross_min_at"), s.get("hours_net_differs")]
                          for n, s in stats.items()]))
        out.append(table(["run", "jump", "common: hours J below", "survives", "own: hours below", "survives"],
                         [[n, k, s[k]["hours_below_common"], s[k]["survives_common"], s[k]["hours_below_own"],
                           s[k]["survives_own"]] for n, s in stats.items() if s["hours"] for k in ("c2c", "pch")]))
        head = ["run", "jump", "below common: first", "last", "episodes", "without each top bar: common", "own"]
        out.append(table(head,
                         [[n, k, s[k].get("first_below"), s[k].get("last_below"), s[k].get("episodes", 0),
                           s[k]["hours_below_common_without_top_bar"], s[k]["hours_below_own_without_top_bar"]]
                          for n, s in stats.items() if s["hours"] for k in ("c2c", "pch")]))
        nxt = [f"{c} {k} {pct(w[k]['next_move'], 2)} at {w[k]['next_at']}"
               for c, w in worst.items() for k in ("c2c", "pch")]
        out.append("Next-worst bars: " + "; ".join(nxt) + ". Hours are strongly autocorrelated: p1 and the "
                   "counts come from a few episodes, not independent draws. "
                   "Highs are perp last trades; a mark-price engine might not liquidate on a wick.\n")
        out.append("common = one J equal to the largest worst jump of the assets held; own = each asset at its own "
                   "worst jump at once. Closes only: a position opened at the next open is not covered for that bar.\n")
    out.append("Run 03 " + result["run_03_reverse_stress"] + "\n")
    if "event_check" in result:
        head = ["liquidation", "J before", "perp highs", "weighted, all at high", "first asset only", "J below move"]
        body = []
        for e in result["event_check"]:
            highs = ", ".join(f"{c} {pct(m)}" for c, m in e["moves_high"].items())
            alone = f"{e['first_walked']} {pct(e['weighted_first_asset_only'])}"
            body.append([e["at"], pct(e["j_before"]), highs, pct(e["weighted_all_at_high"]), alone, e["passes"]])
        out.append(table(head, body))
        out.append("Bankrupt wallet at run 02 liquidations (USDT):\n")
        out.append(table(["time", "wallet at prior close", "equity logged", "cash after close-out", "deficit"],
                         [[b["at"], f"{b['wallet_prior_close']:.2f}", f"{b['equity_logged']:.2f}",
                           f"{b['cash_after']:.2f}", f"{b['deficit']:.2f}"] for b in result["bankrupt_wallet"]]))
        total = sum(b["deficit"] for b in result["bankrupt_wallet"])
        out.append(f"Total deficit {total:.2f}. The engine charges it to the desk: it is already inside "
                   "run 02's net PnL. "
                   "Had the venue socialised it, 02 would show that much more (static).\n")
    if "counterparty" in result:
        c = result["counterparty"]
        out.append("### 3a. Venue default, run 01\n")
        out.append(f"LGD segregated = perp wallet / equity over {c['hours']} hours: "
                   f"mean {pct(c['lgd_seg_mean'], 2)}, max "
                   f"{pct(c['lgd_seg_max'], 2)}, min {pct(c['lgd_seg_min'], 2)}; LGD unified 100 %. Residual long spot "
                   f"if the short disappears, over equity: mean {pct(c['spot_over_equity_mean'], 1)}, max "
                   f"{pct(c['spot_over_equity_max'], 1)}. Assumes spot at a separate custodian with zero default "
                   "probability (in the simulation it is on BINANCESPOT); bridge money is attributed to neither.\n")
    if "default_probability" in result:
        d = result["default_probability"]
        out.append(f"CAGR 01 {pct(d['cagr_01'])}, 03 {pct(d['cagr_03'])}, spread {pct(d['spread'])}; "
                   f"per average notional "
                   f"{1e4 * d['spread_per_notional']:.1f} bps; average notional "
                   f"{d['average_notional']['segregated']:.0f} / {d['average_notional']['unified']:.0f}.\n")
        out.append(table(["implied annual default probability p*", *next(iter(d["p_star"].values()))],
                         [[k, *(pct(v) for v in row.values())] for k, row in d["p_star"].items()]))
        out.append("Expected-value break-even for a risk-neutral desk. cagr_books_as_run compares different notionals. "
                   "per_notional_over_lgd mixes a per-notional return with a per-equity loss (shown for completeness); "
                   "the equal_notional columns multiply by notional / equity first. "
                   "As run includes what segregation costs in "
                   "carried notional; equal notional removes it: two different questions. Neither counts the loss on "
                   "the unhedged spot after a perp venue default.\n")
    if "counterparty" in result:
        c = result["counterparty"]
        out.append("### 3b. USDT depeg of -5 % (USD PnL on run 01, hourly)\n")
        out.append(table(["case.component", "mean USD", "worst USD"],
                         [[k, f"{v['mean']:.2f}", f"{v['worst']:.2f}"] for k, v in c["depeg"].items()]))
        out.append("Worst components fall at different hours and need not add to the worst total.\n")
        out.append(f"adjusting = USDT quotes rise {pct(c['perp_rise_in_usdt'])} (coins unchanged in USD); unchanged = "
                   "USDT quotes fixed, so coins marked at them lose 5 % too; wallets_only = only cash and margin lose "
                   "5 %. Under adjusting quotes the minimum buffer is "
                   f"{pct(c['depeg_min_buffer_adjusting'])}; hours liquidated {c['depeg_hours_liquidated']} of "
                   f"{c['hours_short']}.\n")
    if "bridge_delay" in result:
        b = result["bridge_delay"]
        r = b["reproduction"]
        out.append("### 3c. Bridge delay, run 01 re-simulated (diagnostic, not a parameter search)\n")
        out.append(f"24 h gate: {r['log']}; trims {r['trims_resim']} vs event_log "
                   f"{r['trims_event_log']}; J against the "
                   f"file rebuild over {r['j_hours_common']} hours, max gap {fmt(r['j_max_gap'], 10)}, unmatched hours "
                   f"{r['j_hours_only_one_side']}.\n")
        out.append(table(["delay h", "liquidated positions", "net PnL", "LaR trims", "transfers", "min J", "at"],
                         [[k, v["liquidated_positions"], f"{v['net_pnl']:.2f}", v["lar_trims"], v["transfer_requests"],
                           pct(v["min_j"], 2), v["min_j_at"]] for k, v in b["delays"].items()]))
        out.append("Net PnL differences between delays are path noise, not a benefit of a slower bridge.\n")
    return "\n".join(out)


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("runs", nargs="+")
    p.add_argument("--csv", action="append", default=[])
    p.add_argument("--cash")
    a = p.parse_args()
    found = [Run(folder) for folder in a.runs]
    runs = {r.run_id[:2]: r for r in found}
    data = Data(a.csv, sorted(set(found[0].assets)), *window_of(found[0].config)) if a.csv else None
    print(markdown(analyse(runs, data, csv=[pathlib.Path(f) for f in a.csv] or None)))


if __name__ == "__main__":
    sys.exit(main())
