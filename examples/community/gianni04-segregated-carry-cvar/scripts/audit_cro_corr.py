"""BTC/ETH dependence, Euler decomposition of the basis CVaR99, and a Gaussian delta-normal benchmark.

Ex-post, read-only diagnostic. It was designed after the out-of-sample period had been seen: nothing here may be
used to tune the strategy, and every variant computed is reported.
Factors: (a) 1-day hedged clean returns and (c) 3-day upside perp excursions (max high of (T, T + 3 d] / close(T) - 1),
both sampled every 8 h exactly as the strategy does, and (b) the 8 h funding rates. Sampled from the first risk row of
the run to the end of its data. (a) overlaps 3 times and (c) 9 times, so counts overstate independent information.

Calm: observations whose trailing 30-day volatility of the 8 h log return of the equal-weight BTC/ETH perp, measured
before the observation starts, is at or below its median. Worst p %: the n - ceil(n (1 - p)) largest joint scores,
score = loss of the 50/50 book for (a), mean excursion for (c), mean funding (low side and high side) for (b).
lambda(q) = P(Y > y_q | X > x_q), x_q = x(ceil(n q)), strict exceedance, X = BTC, Y = ETH.
Euler component of asset i: its loss averaged under the Acerbi-Tasche weights of the joint loss. Days tied at the
quantile share the weight at that value equally.
Gaussian: mean and covariance (ddof 1) of the same window samples, VaR = mean + z sd, CVaR = mean + sd pdf(z) / 1 %.
"""
import math
import sys
from bisect import bisect_left, bisect_right
from statistics import NormalDist

sys.dont_write_bytecode = True

import audit_cro_window as cw  # noqa: E402
import audit_stats as st  # noqa: E402
from audit_io import DAY, window_of  # noqa: E402

HORIZON = 3 * DAY
MIN_POINTS = 5
VOL_LOOKBACK = 90  # 8 h returns, 30 days
TAIL_Q = (90, 95, 99)


def pearson(x, y):
    if len(x) < 2:
        return None
    mx, my = math.fsum(x) / len(x), math.fsum(y) / len(y)
    sxx = math.fsum((a - mx) ** 2 for a in x)
    syy = math.fsum((b - my) ** 2 for b in y)
    if sxx <= 0 or syy <= 0:
        return None
    return math.fsum((a - mx) * (b - my) for a, b in zip(x, y)) / math.sqrt(sxx * syy)


def average_ranks(values):
    order = sorted(range(len(values)), key=values.__getitem__)
    ranks, i = [0.0] * len(values), 0
    while i < len(order):
        j = i
        while j + 1 < len(order) and values[order[j + 1]] == values[order[i]]:
            j += 1
        for k in range(i, j + 1):
            ranks[order[k]] = (i + j) / 2 + 1
        i = j + 1
    return ranks


def tail_dependence(x, y, percent):
    """Exceedance counts and lambda(q); lambda is None with fewer than 5 conditioning points."""
    n = len(x)
    k = cw.rank(n, percent)
    xq, yq = sorted(x)[k - 1], sorted(y)[k - 1]
    nx, ny = sum(a > xq for a in x), sum(b > yq for b in y)
    joint = sum(a > xq and b > yq for a, b in zip(x, y))
    return {"q": percent / 100, "n": n, "n_x": nx, "n_y": ny, "joint": joint,
            "lambda": joint / nx if nx >= MIN_POINTS else None, "independent": ny / n}


def gaussian_conditional_corr(x, y, percent_worst):
    """Correlation a bivariate normal with this covariance shows when X + Y is in its worst p % (selection effect)."""
    _, cov = cw.mean_cov(list(zip(x, y)))
    q = 1 - percent_worst / 100
    z = NormalDist().inv_cdf(q)
    mills = NormalDist().pdf(z) / (1 - q)
    shrink = mills * mills - z * mills  # 1 - variance of a standard normal truncated below z
    c = [cov[0][0] + cov[0][1], cov[1][0] + cov[1][1]]
    s2 = c[0] + c[1]
    if s2 <= 0:
        return None
    m = [[cov[i][j] - shrink * c[i] * c[j] / s2 for j in range(2)] for i in range(2)]
    return m[0][1] / math.sqrt(m[0][0] * m[1][1]) if m[0][0] > 0 and m[1][1] > 0 else None


def conditional(x, y, score, percent_worst):
    """Pearson over the worst p % of the joint score (stable order: score, then time)."""
    n = len(x)
    m = n - cw.rank(n, 100 - percent_worst)
    picked = sorted(range(n), key=lambda i: (score[i], i))[n - m:] if m else []
    rho = pearson([x[i] for i in picked], [y[i] for i in picked]) if m >= MIN_POINTS else None
    return {"n": m, "rho": rho, "gaussian_same_cov": gaussian_conditional_corr(x, y, percent_worst)}


def dependence(x, y, calm, scores, tails):
    """scores = {label: joint score}, larger is worse; tails = {label: sign applied to x and y}."""
    out = {"n": len(x), "pearson": pearson(x, y), "spearman": pearson(average_ranks(x), average_ranks(y))}
    for name, flag in (("calm", True), ("not_calm", False)):
        ids = [i for i, c in enumerate(calm) if c is flag]
        out[name] = {"n": len(ids), "rho": pearson([x[i] for i in ids], [y[i] for i in ids])
                     if len(ids) >= MIN_POINTS else None}
    out["worst"] = [{"score": label, "share": p, **conditional(x, y, score, p)}
                    for label, score in scores.items() for p in (5, 1)]
    out["lambda"] = [{"tail": label, **tail_dependence([s * v for v in x], [s * v for v in y], q)}
                     for label, s in tails.items() for q in TAIL_Q]
    return out


def excursions(data, coin, first, last):
    """{T: max high of (T, T + 3 d] / close(T) - 1} on the 8 h grid; unfinished horizons are dropped."""
    perp = data.bars[coin, "perp"]
    stamps = sorted(t for t in perp if first < t <= last)
    highs = [float(perp[t][1]) for t in stamps]
    out = {}
    for i, t in enumerate(stamps):
        if t % cw.STEP or t + HORIZON > last:
            continue
        j = bisect_right(stamps, t + HORIZON)
        if j > i + 1:
            out[t] = max(highs[i + 1:j]) / float(perp[t][3]) - 1
    return out


def trailing_vol(data, first, last):
    """(stamps, std of the previous 90 8 h log returns of the equal-weight perp) on the 8 h grid."""
    btc, eth = data.bars["BTC", "perp"], data.bars["ETH", "perp"]
    grid = sorted(t for t in btc.keys() & eth.keys() if first < t <= last and not t % cw.STEP)
    moves = [(math.log(btc[b][3] / btc[a][3]) + math.log(eth[b][3] / eth[a][3])) / 2
             for a, b in zip(grid, grid[1:])]
    stamps, vols = [], []
    for i in range(VOL_LOOKBACK, len(moves) + 1):
        window = [(v,) for v in moves[i - VOL_LOOKBACK:i]]
        stamps.append(grid[i])
        vols.append(math.sqrt(cw.mean_cov(window)[1][0][0]))
    return stamps, vols


def calm_flags(times, lag, stamps, vols):
    known = [vols[max(bisect_right(stamps, t - lag) - 1, 0)] for t in times]
    median = sorted(known)[(len(known) - 1) // 2]
    return [v <= median for v in known]


def factor_dependence(run, data, start):
    first, last = window_of(run.config)
    vol = trailing_vol(data, first, last)
    out = {}

    def paired(btc, eth, low, high):
        times = sorted(t for t in btc.keys() & eth.keys() if low < t <= high)
        return times, [float(btc[t]) for t in times], [float(eth[t]) for t in times]

    times, x, y = paired(*(cw.clean_returns(data, c, first, last) for c in cw.COINS), start, last)
    out["returns"] = dependence(x, y, calm_flags(times, DAY, *vol), {"50/50 loss": [-(a + b) / 2 for a, b in zip(x,
        y)]},
                                {"loss": -1})
    times, x, y = paired(data.funding["BTC"], data.funding["ETH"], start - 1, last)
    mean = [(a + b) / 2 for a, b in zip(x, y)]
    out["funding"] = dependence(x, y, calm_flags(times, cw.STEP, *vol),
                                {"lowest mean funding": [-v for v in mean], "highest mean funding": mean},
                                {"low": -1, "high": 1})
    times, x, y = paired(*(excursions(data, c, first, last) for c in cw.COINS), start - 1, last)
    out["excursions"] = dependence(x, y, calm_flags(times, 0, *vol),
                                   {"mean excursion": [(a + b) / 2 for a, b in zip(x, y)]}, {"upside": 1})
    return out


def euler(parts, percent=99):
    """(joint CVaR, [component per asset]) of per-asset loss lists on common dates; the components add up."""
    total = [math.fsum(row) for row in zip(*parts)]
    n = len(total)
    order = sorted(range(n), key=lambda i: (total[i], i))
    k = cw.rank(n, percent)
    value = total[order[k - 1]]
    mass = (100 * k - n * percent) / 100  # weight on the quantile
    above = [i for i in order[k:] if total[i] > value]
    mass += len(order[k:]) - len(above)  # ranks above k tied with it
    tied = [i for i in range(n) if total[i] == value]
    scale = n * (100 - percent) / 100
    components = [(math.fsum(p[i] for i in above) + mass * math.fsum(p[i] for i in tied) / len(tied)) / scale
                  for p in parts]
    return cw.var_cvar([total[i] for i in order], percent)[1], components


def _mean(values):
    return math.fsum(values) / len(values) if values else None


def _summary(values):
    return {"days": len(values), "mean": _mean(values), "min": min(values, default=None),
            "max": max(values, default=None)}


def _subsets(rows):
    return (("all", rows), ("at_least_5_tail_points", [r for r in rows if r["points"] >= MIN_POINTS]))


def tail_points(n, percent=99):
    """Observations carrying weight in the expected shortfall."""
    return n - cw.rank(n, percent) + (100 * cw.rank(n, percent) > n * percent)


def decomposition(windows):
    """Euler shares and tail diversification ratio of the basis CVaR99 on the daily target book."""
    counts = dict.fromkeys(("both", "one", "none", "non_positive_cvar", "both_below_5_tail_points"), 0)
    rows, residual, logged, finite = [], 0.0, 0.0, 0.0
    for w in windows:
        notionals = [w["notionals"][c] for c in cw.COINS]
        held = sum(v > 0 for v in notionals)
        counts[("none", "one", "both")[held]] += 1
        if held < 2 or len(w["samples"]) < 2:
            continue
        columns = list(zip(*w["samples"]))
        parts = [[-notionals[i] * r for r in columns[i]] for i in range(2)]
        joint, comps = euler(parts)
        single = [cw.var_cvar(sorted(p))[1] for p in parts]
        residual = max(residual, abs(sum(comps) - joint))
        logged = max(logged, abs(joint - w["cvar99"]))
        if joint <= 0 or sum(single) <= 0:
            counts["non_positive_cvar"] += 1
            continue
        if counts["both"] % 50 == 1:  # finite-difference check: N_i dCVaR/dN_i = component i
            for i in range(2):
                bumped = [[v * (1 + 1e-7) for v in p] if j == i else p for j, p in enumerate(parts)]
                finite = max(finite, abs((euler(bumped)[0] - joint) / 1e-7 - comps[i]) / joint)
        points = tail_points(len(w["samples"]))
        counts["both_below_5_tail_points"] += points < MIN_POINTS
        rows.append({"points": points, "share": comps[0] / joint, "notional": notionals[0] / sum(notionals),
                     "ratio": 1 - joint / sum(single)})
    out = {"counts": counts, "max_residual_components_vs_joint": residual, "max_gap_joint_vs_logged_cvar99": logged,
           "max_rel_gap_finite_difference": finite}
    for name, subset in _subsets(rows):
        share, notional = _mean([r["share"] for r in subset]), _mean([r["notional"] for r in subset])
        out[name] = {"days": len(subset), "btc_cvar_share": share, "btc_notional_share": notional,
                     "eth_cvar_share": None if share is None else 1 - share,
                     "eth_notional_share": None if notional is None else 1 - notional,
                     "diversification_ratio": _summary([r["ratio"] for r in subset])}
    return out


def liquidity(run, data, windows):
    """Comonotone sum of single-asset upside CVaR99 (LaR) against the CVaR99 of the weighted joint excursions."""
    first, last = window_of(run.config)
    series = {c: excursions(data, c, first, last) for c in cw.COINS}
    own = {c: sorted(series[c]) for c in cw.COINS}
    joint = sorted(series["BTC"].keys() & series["ETH"].keys())
    rows, gap, checked = [], 0.0, 0
    for w in windows:
        t, perp = w["t"], [w["perp_notionals"][c] for c in cw.COINS]
        total = sum(perp)
        if total <= 0:
            continue
        low, high = t - cw.WINDOW, t - HORIZON
        single = []
        for c in cw.COINS:
            values = sorted(series[c][s] for s in own[c][bisect_right(own[c], low):bisect_right(own[c], high)])
            single.append(max(0.0, cw.var_cvar(values)[1]))
        frozen = perp[0] * single[0] + perp[1] * single[1]
        if w["cvar_up"] is not None:
            gap, checked = max(gap, abs(frozen / total - w["cvar_up"])), checked + 1
        dates = joint[bisect_right(joint, low):bisect_left(joint, high + 1)]
        if min(perp) <= 0 or len(dates) < 2:
            continue
        columns = [[series[c][s] for s in dates] for c in cw.COINS]
        weighted = cw.var_cvar(sorted(perp[0] * a + perp[1] * b for a, b in zip(*columns)))[1]
        como = sum(p * cw.var_cvar(sorted(col))[1] for p, col in zip(perp, columns))
        rows.append({"points": tail_points(len(dates)), "joint": weighted / total, "como": como / total,
                     "frozen": frozen / total, "usdt": como - weighted})
    out = {"cvar_up_days_checked": checked, "max_gap_vs_logged_cvar_up": gap}
    for name, subset in _subsets(rows):
        out[name] = {"days": len(subset),
                     "diversification_ratio": _summary([1 - r["joint"] / r["como"] for r in subset]),
                     "mean_joint_cvar": _mean([r["joint"] for r in subset]),
                     "mean_comonotone_cvar": _mean([r["como"] for r in subset]),
                     "mean_frozen_lar_cvar": _mean([r["frozen"] for r in subset]),
                     "como_over_joint_minus_1": _summary([r["como"] / r["joint"] - 1 for r in subset]),
                     "mean_extra_usdt": _mean([r["usdt"] for r in subset])}
    return out


def shape(values):
    """(skew, excess kurtosis), population moments."""
    skew, kurt = st.moments(values)
    return skew, kurt - 3


def gaussian_backtest(windows):
    """Coverage of the Gaussian and of the logged empirical VaR99 on the same static P&L days."""
    included = [w for w in windows if w["static_pnl"] is not None and w["gauss_var99"] is not None]
    keep = {w["t"] for w in included}
    out = {"days": len(included)}
    for name, var, cvar in (("empirical", "var99", "cvar99"), ("gaussian", "gauss_var99", "gauss_cvar99")):
        flags = cw.calendar_flags(windows, lambda w: -w["static_pnl"] > w[var] if w["t"] in keep else None)
        hit = [w for w in included if -w["static_pnl"] > w[var]]
        sev = st.severity([-w["static_pnl"] for w in hit], [w[cvar] for w in hit])
        if len(hit) < MIN_POINTS:
            sev.update(mean_loss=None, mean_cvar=None, ratio=None)
        out[name] = {**st.coverage(flags, 0.01), "severity": sev}
    book = [w for w in windows if w["gauss_var99"] is not None]
    for name, mine, ref in (("var99", "gauss_var99", "var99"), ("cvar99", "gauss_cvar99", "cvar99")):
        usable = [w for w in book if w[ref] > 0]
        out["ratio_" + name] = {"days": len(usable), "excluded_non_positive": len(book) - len(usable),
                                "mean_of_ratios": _mean([w[mine] / w[ref] for w in usable]),
                                "ratio_of_means": _mean([w[mine] for w in usable]) / _mean([w[ref] for w in usable])
                                if usable else None}
    moments = [shape([-v / sum(w["notionals"].values()) for v in w["losses"]]) for w in book]
    out["window_book_skew"] = _summary([m[0] for m in moments])
    out["window_book_excess_kurtosis"] = _summary([m[1] for m in moments])
    return out


def analyse(runs, data, cash=None):
    if data is None:
        return {"computed": False, "reason": "not computed: no price data"}
    run = runs["01"]
    windows = cw.daily_windows(run, data)
    start = windows[0]["t"]
    first, last = window_of(run.config)
    returns = [cw.clean_returns(data, c, first, last) for c in cw.COINS]
    times = sorted(t for t in returns[0].keys() & returns[1].keys() if t > start)
    btc, eth = ([r[t] for t in times] for r in returns)
    period = {name: dict(zip(("skew", "excess_kurtosis"), shape(v)), n=len(v))
              for name, v in (("BTC", btc), ("ETH", eth), ("50/50", [(a + b) / 2 for a, b in zip(btc, eth)]))}
    return {"computed": True, "window": "OOS" if first >= 1672531200 else "IS",
            "dependence": factor_dependence(run, data, start), "euler": decomposition(windows),
            "liquidity": liquidity(run, data, windows), "gaussian": gaussian_backtest(windows),
            "period_shape": period}


def _f(value, digits=3):
    if value is None:
        return "not estimable"
    return str(value) if isinstance(value, (int, str)) else f"{value:.{digits}f}"


def _table(head, rows):
    lines = ["| " + " | ".join(head) + " |", "|" + "---|" * len(head)]
    return "\n".join(lines + ["| " + " | ".join(_f(v) for v in row) + " |" for row in rows]) + "\n"


def markdown(result):
    if not result["computed"]:
        return result["reason"]
    dep, out = result["dependence"], [f"## Dependence, {result['window']}\n"]
    out.append(_table(["factor", "n", "Pearson", "Spearman", "calm n", "calm rho", "not calm n", "not calm rho"],
                      [[k, d["n"], d["pearson"], d["spearman"], d["calm"]["n"], d["calm"]["rho"], d["not_calm"]["n"],
                        d["not_calm"]["rho"]] for k, d in dep.items()]))
    out.append("Conditioning on an extreme sum biases correlation down mechanically, so it is no evidence of "
               "diversification by itself. Last column: normal pair, same cov. Overlap: n not independent.\n")
    out.append(_table(["factor", "joint score", "worst %", "n", "Pearson", "normal, same cov"],
                      [[k, w["score"], w["share"], w["n"], w["rho"], w["gaussian_same_cov"]]
                       for k, d in dep.items() for w in d["worst"]]))
    out.append(_table(["factor", "tail", "q", "n", "BTC exc.", "ETH exc.", "joint", "lambda", "ETH exc./n", "1-q"],
                      [[k, v["tail"], f"{v['q']:.2f}", v["n"], v["n_x"], v["n_y"], v["joint"], v["lambda"],
                        v["independent"], f"{1 - v['q']:.2f}"] for k, d in dep.items() for v in d["lambda"]]))
    e = result["euler"]
    out.append("## Euler decomposition of basis CVaR99 (target book)\n")
    out.append(f"Days: {e['counts']}. Max residual {e['max_residual_components_vs_joint']:.2g} USDT, "
               f"gap to logged cvar99 {e['max_gap_joint_vs_logged_cvar99']:.2g} USDT, finite difference "
               f"{e['max_rel_gap_finite_difference']:.2g} (relative).\n")
    out.append(_table(["days used", "n", "BTC CVaR share", "BTC notional share", "ETH CVaR share",
                       "ETH notional share", "diversification mean", "min", "max"],
                      [[k, e[k]["days"], e[k]["btc_cvar_share"], e[k]["btc_notional_share"], e[k]["eth_cvar_share"],
                        e[k]["eth_notional_share"], e[k]["diversification_ratio"]["mean"],
                        e[k]["diversification_ratio"]["min"], e[k]["diversification_ratio"]["max"]]
                       for k in ("all", "at_least_5_tail_points")]))
    lar = result["liquidity"]
    out.append("## Upside excursion CVaR99: comonotone sum against joint (held perp notionals)\n")
    out.append(f"cvar_up reconciliation: {lar['cvar_up_days_checked']} days, max gap "
               f"{lar['max_gap_vs_logged_cvar_up']:.2g}. Sum >= joint on a common sample holds by subadditivity; "
               "the data only measure the margin. Each leg keeps its own 3-day maximum, also in the joint figure.\n")
    out.append(_table(["days used", "n", "joint", "comonotone", "LaR as run", "diversification mean", "min", "max",
                       "como/joint-1 mean", "max", "extra USDT before kappa"],
                      [[k, s["days"], f"{s['mean_joint_cvar']:.4f}", f"{s['mean_comonotone_cvar']:.4f}",
                        f"{s['mean_frozen_lar_cvar']:.4f}", s["diversification_ratio"]["mean"],
                        s["diversification_ratio"]["min"], s["diversification_ratio"]["max"],
                        s["como_over_joint_minus_1"]["mean"], s["como_over_joint_minus_1"]["max"], s["mean_extra_usdt"]]
                       for k, s in ((k, lar[k]) for k in ("all", "at_least_5_tail_points")) if s["days"]]))
    g = result["gaussian"]
    out.append(f"## Gaussian delta-normal against empirical, static P&L, {g['days']} days\n")
    rows = []
    for name in ("empirical", "gaussian"):
        v = g[name]
        rows.append([name, v["pof"]["exceedances"], f"{v['pof']['expected']:.1f}", v["pof"]["p"],
                     v["ind"]["p"] if v["ind"]["informative"] else "uninformative", v["cc"]["p"],
                     v["severity"]["ratio"]])
    out.append(_table(["VaR99", "exceed.", "expected", "Kupiec p", "Christoffersen p", "cond. coverage p",
                       "mean loss / mean CVaR"], rows))
    out.append(_table(["gaussian / empirical", "days", "excluded (<= 0)", "mean of ratios", "ratio of means"],
                      [[k, r["days"], r["excluded_non_positive"], r["mean_of_ratios"], r["ratio_of_means"]]
                       for k, r in (("VaR99", g["ratio_var99"]), ("CVaR99", g["ratio_cvar99"]))]))
    out.append(_table(["window book returns", "days", "mean", "min", "max"],
                      [[k, s["days"], s["mean"], s["min"], s["max"]] for k, s in
                       (("skew", g["window_book_skew"]), ("excess kurtosis", g["window_book_excess_kurtosis"]))]))
    out.append(_table(["period returns", "n", "skew", "excess kurtosis"],
                      [[k, v["n"], v["skew"], v["excess_kurtosis"]] for k, v in result["period_shape"].items()]))
    return "\n".join(out)


if __name__ == "__main__":
    print(markdown(analyse(*cw.load(doc=__doc__))))
