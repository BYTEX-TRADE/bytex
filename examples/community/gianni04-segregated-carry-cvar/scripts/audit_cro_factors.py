#!/usr/bin/env python3
"""CRO factor audit: daily OLS on BTC, ETH and realised volatility, tail betas, unhedged hours, autocorrelation.

EX-POST, READ-ONLY diagnostic. It was designed AFTER the out-of-sample window had been seen. Nothing is tuned and no
result is dropped. Definitions:
- run return: simple return of run equity between consecutive 00:00 points (audit_analysis.daily_points).
- R_BTC, R_ETH: simple spot close-to-close return between the same stamps.
- RV(day): sqrt of the sum of squared hourly BTC spot log returns in (t, t+1d], DAILY units, not annualised.
  A missing bar is spanned by one return. The regressor is dRV = RV(t, t+1) - RV(t-1, t).
- HAC: Newey-West, Bartlett kernel, 14 lags, no n/(n-k) correction. Tail-subset slopes use HC1.
- cash: DGS3MO/365 per calendar day, forward-filled, the rate of the day in which the return starts.

usage: audit_cro_factors.py <run dir>... [--csv DIR]... [--cash DGS3MO.csv]
"""
import argparse, json, math, pathlib, sys
from bisect import bisect_right

sys.dont_write_bytecode = True

import audit_analysis as an
import audit_stats as st
from audit_cro_ols import ols, wald_zero
from audit_io import DAY, HOUR, Data, Run, coin_of, iso, rows, secs, window_of
from audit_report import fmt, table

LAGS, TAIL = 14, 0.05
LEDGER = pathlib.Path(__file__).resolve().parents[1] / "configs" / "trial-ledger.json"


class Closes:
    """Spot or perp closes by stamp, with the last close at or before a stamp."""

    def __init__(self, bars):
        self.bars = bars
        self.times = sorted(bars)
        self.close = [float(bars[t][3]) for t in self.times]

    def at(self, t):
        i = bisect_right(self.times, t) - 1
        return self.close[i] if i >= 0 else None

    def realised_vol(self, a, b):
        """(sqrt of summed squared log returns over (a, b], number of returns used)."""
        lo, hi = bisect_right(self.times, a) - 1, bisect_right(self.times, b)
        path = self.close[max(lo, 0):hi]
        return math.sqrt(sum(math.log(q / p) ** 2 for p, q in zip(path, path[1:]))), len(path) - 1


def cash_rates(cash, times):
    """Daily cash rate at each stamp, forward-filled from {day epoch: daily rate}."""
    keys = sorted(cash)
    return [cash[keys[max(bisect_right(keys, t) - 1, 0)]] for t in times]


def load_cash(path):
    return {secs(r["observation_date"] + "T00:00:00"): float(r["DGS3MO"]) / 100 / 365
            for r in rows(path) if r["DGS3MO"] not in ("", ".")}


def cash_comparison(days, cagr, cash):
    """Cash (yield / 365 per calendar day, forward-filled) against the equity points [(t, equity)] of one run."""
    stamps = list(range(days[0][0] // DAY * DAY, days[-1][0], DAY))
    rates = cash_rates(cash, stamps)
    growth = math.prod(1 + r for r in rates)
    by_year = {}
    years = [iso(t)[:4] for t in stamps]
    for year in sorted(set(years)):
        # equity at the first point of the year and at the first point of the next one (or the last point)
        inside = [e for t, e in days if iso(t)[:4] == year]
        later = [e for t, e in days if iso(t)[:4] > year]
        by_year[year] = {"cash": math.prod(1 + r for r, y in zip(rates, years) if y == year) - 1,
                         "strategy": (later[0] if later else inside[-1]) / inside[0] - 1}
    return {"days": len(stamps), "compounded_return": growth - 1, "annual_rate": growth ** (365.25 / len(stamps)) - 1,
            "strategy_cagr": cagr, "share_days_yield_above_cagr": sum(r * 365 > cagr for r in rates) / len(rates),
            "by_year": by_year}


def factor_series(times, btc, eth):
    """R_BTC, R_ETH and dRV for each interval of consecutive stamps, and the count of days with a missing bar."""
    r_btc = [btc.at(b) / btc.at(a) - 1 for a, b in zip(times, times[1:])]
    r_eth = [eth.at(b) / eth.at(a) - 1 for a, b in zip(times, times[1:])]
    vols = [btc.realised_vol(a, b) for a, b in [(times[0] - DAY, times[0]), *zip(times, times[1:])]]
    drv = [b[0] - a[0] for a, b in zip(vols, vols[1:])]
    return r_btc, r_eth, drv, sum(n != 24 for _, n in vols)


def factor_regression(y, r_btc, r_eth, drv, lags=LAGS):
    fit = ols(y, [r_btc, r_eth, drv], lags)
    if fit is None:
        return None
    total = fit["coef"][1] + fit["coef"][2]
    se = math.sqrt(max(fit["cov"][1][1] + fit["cov"][2][2] + 2 * fit["cov"][1][2], 0.0))
    wald = wald_zero(fit, [1, 2])
    return {"n": fit["n"], "r2": fit["r2"], "coef": fit["coef"], "se": fit["se"], "t": fit["t"],
            "alpha_bps_year": fit["coef"][0] * 365 * 1e4, "wald_price_betas": wald, "wald_p": st.chi2_sf(wald, 2),
            "beta_sum": total, "beta_sum_se": se,
            # loss in USDT on 100,000 when BTC and ETH both fall 10 %
            "loss_100k_down10": 0.10 * 100000 * total, "loss_100k_down10_se": 0.10 * 100000 * se}


def tail_count(n, share=TAIL):
    return math.ceil(share * n - 1e-9)


def conditional(y, x, worst, share=TAIL):
    """Slope of y on x within the `share` lowest (worst) or highest days of x, HC1, and the mean of y there."""
    order = sorted(range(len(x)), key=lambda i: x[i], reverse=not worst)[:tail_count(len(x), share)]
    m = len(order)
    if m < 5:
        return {"days": m, "note": "not estimable"}
    ys, xs = [y[i] for i in order], [x[i] for i in order]
    fit = ols(ys, [xs], 0, small_sample=True)
    mean = sum(ys) / m
    sd = math.sqrt(sum((v - mean) ** 2 for v in ys) / (m - 1))
    return {"days": m, "threshold": xs[-1], "mean_factor": sum(xs) / m, "beta": fit["coef"][1] if fit else None,
            "beta_se": fit["se"][1] if fit else None, "mean_return": mean, "mean_return_se": sd / math.sqrt(m),
            "worst_return": min(ys), "indices": order}


def autocorrelations(r, lags=LAGS):
    """Sample autocorrelations rho_1..rho_lags (denominator: full sum of squared deviations)."""
    mean = sum(r) / len(r)
    d = [v - mean for v in r]
    total = sum(v * v for v in d)
    return [sum(a * b for a, b in zip(d[k:], d)) / total if total else 0.0 for k in range(1, lags + 1)]


def bartlett_factor(rho, q):
    """1 + 2 sum_{k=1..q} (1 - k/(q+1)) rho_k: long-run variance over variance."""
    return 1 + 2 * sum((1 - k / (q + 1)) * rho[k - 1] for k in range(1, q + 1))


def eta_cio(rho, q, periods=365):
    f = bartlett_factor(rho, q)
    return math.sqrt(periods / f) if f > 0 else None


def eta_lo(rho, q):
    """Lo (2002) aggregation over q periods; rho_k beyond the supplied lags is taken as 0."""
    v = q + 2 * sum((q - k) * rho[k - 1] for k in range(1, min(q - 1, len(rho)) + 1))
    return q / math.sqrt(v) if v > 0 else None


def sharpe_block(r):
    """Raw and autocorrelation-corrected annual Sharpe of a daily series, with the HAC t-stat of its mean."""
    rho, daily = autocorrelations(r), st.sharpe(r)
    fit = ols(r, [], LAGS)
    etas = {"raw": math.sqrt(365), "bartlett_q5": eta_cio(rho, 5), "bartlett_q14": eta_cio(rho, 14),
            "lo_q365": eta_lo(rho, 365)}
    return {"n": len(r), "rho": rho, "rho_se": 1 / math.sqrt(len(r)),
            "mean_bps_year": sum(r) / len(r) * 365 * 1e4, "hac_t_mean": fit["t"][0],
            "eta": etas, "sharpe": {k: None if v is None else daily * v for k, v in etas.items()}}


def dsr_variants(returns, trial_sharpes, q):
    """DSR with no correction, with both (corrected SR and n_eff), and with each of the two alone."""
    base = st.dsr_from_ledger(returns, trial_sharpes)
    f = bartlett_factor(autocorrelations(returns), q)
    if f <= 0:
        return None
    sr, sr0, n = base["sharpe_daily"], base["sharpe_daily_threshold"], base["observations"]
    skew, kurt, low = base["skew"], base["kurtosis"], sr / math.sqrt(f)
    cases = {"uncorrected": (sr, n), "n_eff only": (sr, n / f), "corrected SR only": (low, n),
             "both: corrected SR and n_eff": (low, n / f)}
    return {"q": q, "variance_factor": f, "n": n, "n_eff": n / f, "threshold_annual": base["threshold_annual"],
            "cases": {name: {"sharpe_annual": s * math.sqrt(365), "T": t,
                             "z": (s - sr0) * math.sqrt(t - 1) / math.sqrt(1 - skew * s + (kurt - 1) / 4 * s * s),
                             "dsr": st.deflated_sharpe(s, sr0, t, skew, kurt)} for name, (s, t) in cases.items()}}


def positions(run, times):
    """{(coin, kind): signed quantity} after the fills stamped at or before each time."""
    held, fills, i, out = {}, sorted(run.fills, key=lambda f: f["t"]), 0, []
    for t in times:
        while i < len(fills) and fills[i]["t"] <= t:
            f = fills[i]
            key = coin_of(f["market"])
            held[key] = held.get(key, 0) + (f["qty"] if f["side"] == "Buy" else -f["qty"])
            i += 1
        out.append(dict(held))
    return out


def unhedged_episodes(run, data):
    """Hours in which spot and perp quantities of a coin do not match, from fills and closes.

    Fills are stamped at the bar close. `engine` compares the closing fill with the close at the start of the hour;
    `held_to_close` is a counterfactual: the same spot quantity marked to the close of the hour.
    """
    times = [t for t, _ in run.equity]
    equity = {t: float(e) for t, e in run.equity}
    books = positions(run, times)
    px = {key: Closes(series) for key, series in data.bars.items()}
    out = []
    for i, t in enumerate(times[:-1]):
        book, nxt = books[i], times[i + 1]
        net = {c: float(book.get((c, "spot"), 0) + book.get((c, "perp"), 0)) for c in run.assets}
        open_coins = [c for c in run.assets if abs(net[c]) > 1e-9]
        if not open_coins:
            continue
        delta = sum(float(book.get((c, k), 0)) * px[c, k].at(t) for c in run.assets for k in ("spot", "perp"))
        closing = [f for f in run.fills if t < f["t"] <= nxt and coin_of(f["market"])[0] in open_coins]
        engine = sum((1 if f["side"] == "Sell" else -1) * float(f["qty"])
                     * (float(f["px"]) - px[coin_of(f["market"])].at(t)) - float(f["commission"]) for f in closing)
        held = sum(net[c] * (px[c, "spot"].at(nxt) - px[c, "spot"].at(t)) for c in open_coins)
        hedged = sum(float(books[i].get((c, k), 0)) * (px[c, k].at(nxt) - px[c, k].at(t))
                     for c in run.assets if c not in open_coins for k in ("spot", "perp"))
        funding = sum(float(f["amount"]) for f in run.funding if t < f["t"] <= nxt)
        opens = [float(f["px"] / data.bars[coin_of(f["market"])][f["t"]][0]) - 1
                 for f in closing if f["t"] in data.bars[coin_of(f["market"])]]
        change = equity[nxt] - equity[t]
        before = equity[t] - equity[times[i - 1]] if i else None
        out.append({"start": iso(t), "hours": (nxt - t) / HOUR, "coins": "+".join(open_coins), "net_delta_usdt": delta,
                    "equity": equity[t], "delta_over_equity": delta / equity[t], "equity_change": change,
                    "engine_pnl_unhedged_legs": engine, "hedged_mtm": hedged, "funding": funding,
                    "residual": change - engine - hedged - funding, "held_to_close_price_only": held,
                    "max_fill_vs_bar_open": max((abs(v) for v in opens), default=None),
                    "equity_change_previous_hour": before,
                    "cause": "forced close" if any(t - HOUR < secs(r["time"]) <= t and r["type"] == "liquidation"
                                                   for r in run.events) else "other"})
    return out


def analyse(runs, data, cash=None, ledger=LEDGER):
    """All factor statistics of one window. runs = {"01": Run, ...}; data = audit_io.Data or None."""
    trials = [float(t["sharpe"]) for t in json.loads(pathlib.Path(ledger).read_text(encoding="utf-8"))["trials"]]
    out = {"runs": {}, "cash": "computed" if cash else "not computed",
           "factors": "computed" if data else "not computed"}
    if data:
        btc, eth = Closes(data.bars["BTC", "spot"]), Closes(data.bars["ETH", "spot"])
    for name, run in runs.items():
        days, curve = an.daily_points(run)
        times = [t for t, _ in days]
        returns = an.returns_of(run)
        entry = out["runs"][name] = {"n": len(returns), "sharpe_raw": sharpe_block(returns)}
        rates = cash_rates(cash, times[:-1]) if cash else None
        if rates:
            excess = [r - c for r, c in zip(returns, rates)]
            entry["sharpe_excess"] = sharpe_block(excess)
            entry["cash_bps_year"] = sum(rates) / len(rates) * 365 * 1e4
        if name == "01":
            if cash:
                cagr = an.stats_of(times, [e for _, e in days], [e for _, e in curve])["cagr"]
                entry["cash_comparison"] = cash_comparison(days, cagr, cash)
            entry["dsr"] = {f"rf0_q{q}": dsr_variants(returns, trials, q) for q in (5, 14)}
            if rates:
                entry["dsr"].update({f"excess_q{q}": dsr_variants(excess, trials, q) for q in (5, 14)})
        if not data:
            continue
        r_btc, r_eth, drv, gaps = factor_series(times, btc, eth)
        entry["ols"] = factor_regression(returns, r_btc, r_eth, drv)
        mb, me = sum(r_btc) / len(r_btc), sum(r_eth) / len(r_eth)
        corr = sum((a - mb) * (b - me) for a, b in zip(r_btc, r_eth)) / math.sqrt(
            sum((a - mb) ** 2 for a in r_btc) * sum((b - me) ** 2 for b in r_eth))
        entry["collinearity"] = {"corr_btc_eth": corr, "rv_days_not_24_returns": gaps}
        if name in ("01", "02"):
            hours = [t for t, _ in run.equity]
            live = {(t - 1) // DAY for t, book in zip(hours, positions(run, hours)) if any(book.values())}
            entry["tails"] = {}
            for label, worst in (("crash", True), ("squeeze", False)):
                cell = conditional(returns, r_btc, worst)
                cell["flat_days"] = sum(times[i] // DAY not in live for i in cell.pop("indices", []))
                entry["tails"][label] = cell
        if name == "02":
            entry["unhedged"] = unhedged_episodes(run, data)
    return out


def markdown(result):
    runs = result["runs"]
    out = [f"## Factor audit (ex post). Price data: {result['factors']}; cash: {result['cash']}\n"]
    if result["factors"] == "computed":
        out.append("### OLS of daily return on R_BTC, R_ETH, dRV (HAC lag 14, no small-sample correction)\n")
        cells = []
        for name, e in runs.items():
            o = e["ols"]
            if o is None:
                cells.append([name, "not estimable"] + [""] * 10)
                continue
            cells.append([name, o["n"], f"{o['coef'][0]:.3e} ({fmt(o['t'][0], 2)})", fmt(o["alpha_bps_year"], 0),
                          *(f"{o['coef'][i]:.5f} ({fmt(o['t'][i], 2)})" for i in (1, 2, 3)), fmt(o["r2"], 4),
                          f"{o['wald_price_betas']:.2f} (p {o['wald_p']:.3g})",
                          f"{o['loss_100k_down10']:.1f} +/- {o['loss_100k_down10_se']:.1f}",
                          fmt(e["collinearity"]["corr_btc_eth"], 3)])
        out.append(table(["run", "n", "alpha/day (t)", "alpha bps/yr", "beta BTC (t)", "beta ETH (t)", "beta dRV (t)",
                          "R2", "Wald BTC=ETH=0", "USDT lost, -10 % (1 se; <0 = gain)", "corr"], cells))
        out.append("Alpha is on raw returns, not over cash. Mean cash rate, bps/yr: "
                   + ", ".join(f"{n} {fmt(e.get('cash_bps_year'), 0)}" for n, e in runs.items())
                   + ". RV days without 24 hourly returns: "
                   + str(next(iter(runs.values()))["collinearity"]["rv_days_not_24_returns"]) + ".\n")
        out.append("### 5 % worst / best BTC days (HC1; mean return is the sturdier figure)\n")
        cells = []
        for name, e in runs.items():
            for label, c in e.get("tails", {}).items():
                if "note" in c:
                    cells.append([name, label, c["days"], c["note"]] + [""] * 6)
                    continue
                cells.append([name, label, c["days"], c["flat_days"], f"{c['threshold']:.4f}",
                              f"{c['mean_factor']:.4f}", f"{c['beta']:.5f}", f"{c['beta_se']:.5f}",
                              f"{c['mean_return'] * 1e4:.2f} +/- {c['mean_return_se'] * 1e4:.2f}",
                              f"{c['worst_return'] * 1e4:.1f}"])
        out.append(table(["run", "tail", "days", "flat", "BTC threshold", "mean BTC", "beta", "se",
                          "mean run return bps", "worst bps"], cells))
    if "cash_comparison" in runs.get("01", {}):
        c = runs["01"]["cash_comparison"]
        out.append(f"### Run 01 against cash\n\nCash compounded over {c['days']} days {100 * c['compounded_return']:.2f} % "
                   f"({100 * c['annual_rate']:.2f} % a year); run CAGR {100 * c['strategy_cagr']:.2f} %; yield above "
                   f"it on {100 * c['share_days_yield_above_cagr']:.1f} % of days.\n")
        out.append(table(["year", "run %", "cash %"], [[y, f"{100 * v['strategy']:.2f}", f"{100 * v['cash']:.2f}"]
                                                       for y, v in c["by_year"].items()]))
    if "01" in runs:
        out.append("### Autocorrelation of run 01 daily returns, lags 1..14\n")
        out.append(table(["series", "se", *(str(k) for k in range(1, 15))],
                         [[kind, fmt(runs["01"][kind]["rho_se"], 3), *(fmt(v, 3) for v in runs["01"][kind]["rho"])]
                          for kind in ("sharpe_raw", "sharpe_excess") if kind in runs["01"]]))
    out.append("### Sharpe, corrected for autocorrelation (Bartlett weights, q lags; Lo q=365 with rho=0 past 14)\n")
    cells = []
    for name, e in runs.items():
        for kind in ("sharpe_raw", "sharpe_excess"):
            if kind in e:
                s = e[kind]
                cells.append([name, "rf=0" if kind == "sharpe_raw" else "excess", s["n"], fmt(s["mean_bps_year"], 0),
                              *(fmt(v, 2) for v in s["sharpe"].values()), fmt(s["hac_t_mean"], 2),
                              fmt(s["rho"][0], 3), fmt(sum(s["rho"]), 3)])
    out.append(table(["run", "series", "n", "mean bps/yr", "raw", "Bartlett q5", "Bartlett q14", "Lo q365",
                      "HAC t mean", "rho1", "sum rho1..14"], cells))
    if "01" in runs:
        out.append("### Deflated Sharpe Ratio, run 01 (threshold and trials: rf=0, NOT autocorrelation-corrected)\n")
        cells = []
        for key, d in runs["01"]["dsr"].items():
            if d is None:
                cells.append([key, "not estimable"] + [""] * 6)
                continue
            for case, c in d["cases"].items():
                cells.append([key, case, f"{d['variance_factor']:.3f}", f"{c['T']:.0f}", f"{c['sharpe_annual']:.2f}",
                              f"{d['threshold_annual']:.2f}", f"{c['z']:.2f}", f"{c['dsr']:.6g}"])
        out.append(table(["series, q", "case", "VIF", "T", "Sharpe", "threshold", "z", "DSR"], cells))
        out.append("Using the corrected Sharpe together with n_eff applies the variance factor twice; "
                   "'n_eff only' is the consistent correction.\n")
    if "02" in runs and "unhedged" in runs["02"]:
        out.append("### Run 02 unhedged hours (from fills)\n")
        keys = ["start", "hours", "coins", "cause", "net_delta_usdt", "equity", "delta_over_equity", "equity_change",
                "engine_pnl_unhedged_legs", "hedged_mtm", "funding", "residual", "held_to_close_price_only",
                "equity_change_previous_hour", "max_fill_vs_bar_open"]
        out.append(table(["field", *(f"#{i + 1}" for i in range(len(runs["02"]["unhedged"])))],
                         [[k, *(fmt(e[k], 6 if k == "max_fill_vs_bar_open" else 3 if k == "delta_over_equity" else 2)
                                for e in runs["02"]["unhedged"])] for k in keys]))
        out.append("held_to_close_price_only is a counterfactual, price only, before fees: the engine filled the closing "
                   "order at the bar open. engine_pnl_unhedged_legs includes fees.\n")
    return "\n".join(out)


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("runs", nargs="+")
    p.add_argument("--csv", action="append", default=[])
    p.add_argument("--cash")
    a = p.parse_args()
    loaded = [Run(folder) for folder in a.runs]
    runs = {r.run_id[:2]: r for r in loaded}
    coins = sorted(set(loaded[0].assets) | {"BTC", "ETH"})
    data = Data(a.csv, coins, *window_of(loaded[0].config)) if a.csv else None
    cash = load_cash(a.cash) if a.cash and pathlib.Path(a.cash).exists() else None
    print(markdown(analyse(runs, data, cash)))


if __name__ == "__main__":
    main()
