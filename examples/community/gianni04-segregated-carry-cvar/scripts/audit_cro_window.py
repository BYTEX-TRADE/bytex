"""Rebuild the 365-day BTC/ETH sample window behind each 00:00 risk row of a run with separate wallets.

Ex-post, read-only diagnostic. It was designed after the out-of-sample period had been seen: nothing here may be
used to tune the strategy.

Sample (Sample() in SegregatedCarryStrategy.Signal.cs): every 8 h, for an asset with spot and perp bars both at t and
at t - 24 h, r(t) = ((S(t) - S0) - (P(t) - P0)) / S0 + funding rates stamped in (t - 24 h, t]. A risk row at t keeps
t - 365 d < T <= t. Missing bars are skipped, never filled. The book is {target_qty x logged spot_px} of the assets
with a positive target; its losses are -sum(notional x r) over the days where every booked asset has a sample.
VaR = x(k), k = ceil(n a) on ascending losses; CVaR = Acerbi-Tasche, ((k - n a) x(k) + sum above k) / (n (1 - a)).
Consecutive samples overlap (8 h sampling of a 24 h return), so they are not independent observations.
"""
import argparse
import math
import pathlib
import sys
from bisect import bisect_right
from decimal import Decimal
from statistics import NormalDist

sys.dont_write_bytecode = True

import audit_analysis  # noqa: E402
import audit_stats as st  # noqa: E402
from audit_io import DAY, HOUR, Data, Run, iso, secs, window_of  # noqa: E402

COINS = ("BTC", "ETH")
WINDOW = 365 * DAY
STEP = 8 * HOUR


def rank(n, percent):
    """k = ceil(n * percent / 100) in integers, within 1..n."""
    return min(max((n * percent + 99) // 100, 1), n)


def var_cvar(ascending, percent=99):
    """(VaR, expected shortfall) of ascending losses; (0, 0) without any, as TailStatistics does."""
    n = len(ascending)
    if not n:
        return 0.0, 0.0
    k = rank(n, percent)
    var = ascending[k - 1]
    total = (100 * k - n * percent) / 100 * var + math.fsum(ascending[k:])
    return var, total / (n * (100 - percent) / 100)


def gaussian(mu, cov, notionals, alpha):
    """Delta-normal (VaR, CVaR) as a loss: loss = -notionals . r with r ~ N(mu, cov)."""
    size = range(len(notionals))
    mean = -sum(notionals[i] * mu[i] for i in size)
    sd = math.sqrt(max(sum(notionals[i] * cov[i][j] * notionals[j] for i in size for j in size), 0.0))
    z = NormalDist().inv_cdf(alpha)
    return mean + z * sd, mean + sd * NormalDist().pdf(z) / (1 - alpha)


def mean_cov(samples):
    """Mean vector and covariance matrix (ddof 1) of a list of equal-length tuples."""
    n, size = len(samples), len(samples[0])
    columns = list(zip(*samples))
    mu = [math.fsum(c) / n for c in columns]
    centred = [[v - m for v in c] for c, m in zip(columns, mu)]
    cov = [[math.fsum(a * b for a, b in zip(centred[i], centred[j])) / (n - 1) if n > 1 else 0.0
            for j in range(size)] for i in range(size)]
    return mu, cov


def clean_returns(data, coin, first, last):
    """{t: 1-day hedged return} on the 8 h grid, for bars in (first, last] and funding in [first, last)."""
    spot, perp = data.bars[coin, "spot"], data.bars[coin, "perp"]
    funding = sorted((t, r) for t, r in data.funding[coin].items() if first <= t < last)
    stamps = [t for t, _ in funding]
    out = {}
    for t in sorted(spot.keys() & perp.keys()):
        prior = t - DAY
        if t % STEP or not (first < prior and t <= last) or prior not in spot or prior not in perp:
            continue
        s0, p0 = spot[prior][3], perp[prior][3]
        paid = sum((r for _, r in funding[bisect_right(stamps, prior):bisect_right(stamps, t)]), Decimal(0))
        out[t] = float((spot[t][3] - s0 - (perp[t][3] - p0)) / s0 + paid)
    return out


def _book_samples(series, held, keys, t):
    """(btc, eth) tuples of the dates in (t - 365 d, t] where every held asset has a sample; 0 for an unheld gap."""
    low, high = bisect_right(keys, t - WINDOW), bisect_right(keys, t)
    return [tuple(series[c].get(s, 0.0) for c in COINS) for s in keys[low:high] if all(s in series[c] for c in held)]


def daily_windows(run, data):
    """One dict per risk row (see module docstring). 'samples' are the joint (btc, eth) returns of the window,
    'losses' the ascending losses the strategy used. static_pnl / actual_pnl are None on the days that
    audit_analysis.var_backtest excludes (flat target, or no row on the next calendar day)."""
    if run.unified:
        raise ValueError("daily_windows expects a run with separate wallets")
    first, last = window_of(run.config)
    series = {c: clean_returns(data, c, first, last) for c in COINS}
    joint_keys = sorted(series["BTC"].keys() & series["ETH"].keys())
    joint = [(series["BTC"][t], series["ETH"][t]) for t in joint_keys]
    own = {c: sorted(series[c]) for c in COINS}
    by_time = {secs(r["time"]): r for r in run.risk}
    out = []
    for t, row in sorted(by_time.items()):
        low, high = bisect_right(joint_keys, t - WINDOW), bisect_right(joint_keys, t)
        qty = {c: float(row.get(f"{c}_target_qty") or 0) for c in COINS}
        notionals = {c: qty[c] * float(row[f"{c}_spot_px"]) if qty[c] > 0 else 0.0 for c in COINS}
        held = [c for c in COINS if qty[c] > 0]
        samples = joint[low:high]
        if len(held) == 1:
            book = _book_samples(series, held, own[held[0]], t)
        else:
            book = samples if held else []
        vector = [notionals[c] for c in COINS]
        total = sum(vector)
        losses = sorted(-(vector[0] * b + vector[1] * e) for b, e in book)
        gauss = gaussian(*mean_cov(book), vector, 0.99) if len(book) > 1 else (None, None)
        static, actual = None, None
        nxt = by_time.get(t + DAY)
        if nxt is not None and any(float(row[f"{c}_target_qty"]) for c in run.assets):
            static = 0.0
            for c in run.assets:
                q, s0, p0 = float(row[f"{c}_target_qty"]), float(row[f"{c}_spot_px"]), float(row[f"{c}_perp_px"])
                static += q * ((float(nxt[f"{c}_spot_px"]) - s0) - (float(nxt[f"{c}_perp_px"]) - p0))
                if run.funding_settled:
                    static += q * s0 * float(nxt[f"{c}_funding_24h"])
            actual = float(Decimal(nxt["equity"]) - Decimal(row["equity"]))
        perp = {c: float(row.get(f"{c}_perp_qty") or 0) * float(row.get(f"{c}_perp_px") or 0) for c in COINS}
        out.append({"t": t, "notionals": notionals, "perp_notionals": perp,
                    "weights": {c: (notionals[c] / total if total else 0.0) for c in COINS},
                    "samples": samples, "last_sample_t": joint_keys[high - 1] if high > low else None,
                    "losses": losses, "book_n": len(book),
                    "var95": float(row["var95"]), "var99": float(row["var99"]), "cvar99": float(row["cvar99"]),
                    "cvar_up": float(row["cvar_up"]) if row.get("cvar_up") else None,
                    "static_pnl": static, "actual_pnl": actual, "gauss_var99": gauss[0], "gauss_cvar99": gauss[1]})
    return out


def calendar_flags(windows, flag):
    """Exceedance flags on every calendar day from the first to the last row; None = excluded or missing."""
    by_time = {w["t"]: w for w in windows}
    return [flag(by_time[t]) if t in by_time else None for t in range(windows[0]["t"], windows[-1]["t"] + 1, DAY)]


def reconcile(run, windows):
    """Largest gaps between the rebuilt window and the frozen logs."""
    gaps = {k: {"abs": 0.0, "rel": 0.0, "at": None} for k in ("var95", "var99", "cvar99")}
    static_gap, static_checked, mismatch = 0.0, 0, 0
    by_time = {w["t"]: w for w in windows}
    for w in windows:
        if any(w["notionals"].values()) and w["book_n"] != len(w["samples"]):
            mismatch += 1
        rebuilt = dict(zip(("var99", "cvar99"), var_cvar(w["losses"], 99)))
        rebuilt["var95"] = var_cvar(w["losses"], 95)[0]
        for name, gap in gaps.items():
            d = abs(rebuilt[name] - w[name])
            if d > gap["abs"]:
                gap.update({"abs": d, "at": iso(w["t"])})
            if abs(w[name]) > 1:
                gap["rel"] = max(gap["rel"], d / abs(w[name]))
        nxt = by_time.get(w["t"] + DAY)
        if w["static_pnl"] is not None and run.funding_settled and nxt and nxt["last_sample_t"] == nxt["t"]:
            pnl = sum(w["notionals"][c] * nxt["samples"][-1][i] for i, c in enumerate(COINS))
            static_gap, static_checked = max(static_gap, abs(pnl - w["static_pnl"])), static_checked + 1
    mine = st.coverage(calendar_flags(windows, lambda w: None if w["static_pnl"] is None
                                      else -w["static_pnl"] > w["var99"]), 0.01)
    theirs = audit_analysis.var_backtest(run)["static99"]
    return {"rows": len(windows), "rows_with_book": sum(any(w["notionals"].values()) for w in windows),
            "rows_book_dates_differ_from_joint": mismatch, "gaps": gaps,
            "static_pnl_vs_window_max_gap_usdt": static_gap, "static_pnl_days_checked": static_checked,
            "static99_coverage_equals_var_backtest": mine == theirs,
            "static99_exceedances": mine["pof"]["exceedances"] if mine["pof"] else None,
            "static99_days": mine["pof"]["n"] if mine["pof"] else 0}


def analyse(runs, data, cash=None):
    """Reconciliation of run 01 against its logs."""
    if data is None:
        return {"computed": False, "reason": "not computed: no price data"}
    run = runs["01"]
    return {"computed": True, **reconcile(run, daily_windows(run, data))}


def markdown(result):
    if not result["computed"]:
        return result["reason"]
    lines = ["| logged column | max abs gap (USDT) | max rel gap (|x| > 1) | at |", "|---|---|---|---|"]
    for name, g in result["gaps"].items():
        lines.append(f"| {name} | {g['abs']:.3g} | {g['rel']:.3g} | {g['at']} |")
    lines.append("")
    lines += [f"- {k}: {v}" for k, v in result.items() if k not in ("gaps", "computed")]
    return "\n".join(lines)


def load(argv=None, doc=__doc__):
    """Same arguments as verify_backtest.py; returns (runs, data, cash)."""
    p = argparse.ArgumentParser(description=doc, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("runs", nargs="+")
    p.add_argument("--csv", action="append", default=[])
    p.add_argument("--cash")
    a = p.parse_args(argv)
    runs = {pathlib.Path(folder).name[:2]: Run(folder) for folder in a.runs}
    first, last = window_of(runs["01"].config)
    data = Data(a.csv, COINS, first, last) if a.csv else None
    return runs, data, None


if __name__ == "__main__":
    loaded = load()
    print(markdown(analyse(*loaded)))
