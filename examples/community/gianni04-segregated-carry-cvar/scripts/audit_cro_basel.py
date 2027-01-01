#!/usr/bin/env python3
"""CRO diagnostic: Basel traffic light and Acerbi-Szekely (2014) expected-shortfall tests of the 1-day 99 % forecast.

EX-POST and read-only. Designed after the OOS window was seen; nothing is tuned and every variant is reported.

usage: audit_cro_basel.py <run dir>... --csv DIR... [--cash FILE]     (only run 01 is used; cash is not needed)
Observations are the held days of audit_analysis.var_backtest (flat days excluded), so 250 observations are 250 held
days, not a calendar year. Loss L_t is USDT from 00:00 of day t to 00:00 of t+1; dates shown are forecast dates t.
The zones are an analogy: this book is not a regulated trading desk.

Basel rule as returned by a model summary of the BIS page of MAR32 (in force 2023-01-01); paragraph numbers are
UNVERIFIED against the original text: 32.4 one-day VaR against actual and hypothetical
P&L over 12 months; 32.5(1) bank-wide, exceptions are counted separately and the larger count is taken; 32.5(2) a day
with unavailable P&L or VaR counts as an exception; 32.9 table: green 0-4, amber 5-9, red 10+ (250 observations);
32.26 fees and commissions are excluded from both P&L series. Our fee-inclusive "actual" series is therefore stricter
than the regulation, and "static" is only a stand-in for hypothetical P&L (target quantities, funding, no fees).

Acerbi-Szekely, with losses positive: Z2 = 1 - sum(L_t 1{L_t > VaR_t} / CVaR_t) / (T (1 - alpha)),
Z1 = 1 - mean(L_t / CVaR_t over exceedances). Negative means the tail was underestimated; p-values are one-sided.
"""
import argparse, math, pathlib, random, sys
from statistics import NormalDist

sys.dont_write_bytecode = True

import audit_analysis as an
from audit_io import DAY, Data, Run, iso, secs, window_of
from audit_report import fmt, table

ALPHA, SEED, DRAWS, WIDTH, MIN_POINTS = 0.99, 20261230, 10_000, 250, 5
NORMAL = NormalDist()
Z99 = NORMAL.inv_cdf(ALPHA)
ES99 = NORMAL.pdf(Z99) / (1 - ALPHA)  # standard normal expected shortfall
POWER_SCALES = (1.25, 1.5, 2.0)


# ----- held days and Basel -----
def held_days(run):
    """The observations of audit_analysis.var_backtest with their P&L (same loop, which only returns coverage)."""
    by_time = {secs(r["time"]): r for r in run.risk}
    out = []
    for t in sorted(by_time):
        row, nxt = by_time[t], by_time.get(t + DAY)
        target = {c: float(row[f"{c}_target_qty"]) for c in run.assets}
        if nxt is None or not any(target.values()):
            continue
        static = 0.0
        for c in run.assets:
            q, s0, p0 = target[c], float(row[f"{c}_spot_px"]), float(row[f"{c}_perp_px"])
            static += q * ((float(nxt[f"{c}_spot_px"]) - s0) - (float(nxt[f"{c}_perp_px"]) - p0))
            if run.funding_settled:
                static += q * s0 * float(nxt[f"{c}_funding_24h"])
        out.append({"t": t, "static": static, "actual": float(nxt["equity"]) - float(row["equity"]),
                    "var99": float(row["var99"]), "cvar99": float(row["cvar99"])})
    return out


def zone(exceptions):
    return "Green" if exceptions <= 4 else "Yellow" if exceptions <= 9 else "Red"


def rolling_counts(flags, width=WIDTH):
    """Exceptions in each window of `width` consecutive observations; [] when there are fewer observations."""
    if len(flags) < width:
        return []
    total = sum(flags[:width])
    counts = [total]
    for i in range(width, len(flags)):
        total += flags[i] - flags[i - width]
        counts.append(total)
    return counts


def traffic_light(counts, times, width=WIDTH):
    """Summary of rolling counts; times are the forecast dates of all observations."""
    if not counts:
        return {"windows": 0, "note": f"not estimable: {len(times)} observations < {width}"}
    worst = max(counts)
    ends = [times[i + width - 1] for i, c in enumerate(counts) if c == worst]
    share = {z: sum(zone(c) == z for c in counts) / len(counts) for z in ("Green", "Yellow", "Red")}
    return {"observations": len(times), "windows": len(counts), "non_overlapping": len(times) // width, **share,
            "max": worst, "max_first_end": iso(ends[0])[:10], "max_last_end": iso(ends[-1])[:10],
            "windows_at_max": len(ends), "last": counts[-1], "last_zone": zone(counts[-1]),
            "last_window_calendar_days": (times[-1] - times[-width]) // DAY + 1}


# ----- expected shortfall tests -----
def var_es(losses):
    """Engine convention (TailStatistics.cs): VaR = x(k), k = ceil(.99 n); Acerbi-Tasche CVaR. Also k - .99 n."""
    x = sorted(losses)
    n = len(x)
    k = -(-n * 99 // 100)
    w = (100 * k - 99 * n) / 100
    return x[k - 1], (sum(x[k:]) + w * x[k - 1]) / (n * 0.01), w, x


def statistics_of(obs):
    """obs: [(loss, var, cvar)] -> Z2, Z1, exceedances, and the ratio of means of audit_stats.severity."""
    hit = [(l, v, c) for l, v, c in obs if l > v]
    total = sum(l / c for l, _, c in hit)
    largest = max((l / c for l, _, c in hit), default=0.0)
    return {"T": len(obs), "exceedances": len(hit), "expected": len(obs) * (1 - ALPHA),
            "z2": 1 - total / (len(obs) * (1 - ALPHA)),
            "z1": 1 - total / len(hit) if len(hit) >= MIN_POINTS else None,
            "mean_loss_over_cvar": total / len(hit) if len(hit) >= MIN_POINTS else None,
            # diagnostic only: Z1 without the largest L/CVaR day; the headline Z1 keeps every day
            "z1_without_largest": 1 - (total - largest) / (len(hit) - 1) if len(hit) > MIN_POINTS else None,
            "ratio_of_means": (sum(l for l, _, _ in hit) / sum(c for _, _, c in hit)
                               if len(hit) >= MIN_POINTS else None)}


def window_days(windows, scale=1.0, smoothed=False, severity_only=False):
    """Per day (probability of exceedance, n, L/CVaR of the samples that exceed VaR) under losses scale * window.

    `severity_only` stretches only the excess over VaR (VaR + scale * (L - VaR)): same exceedance frequency.
    `smoothed` also lets the VaR sample itself count with its weight k - .99 n, so that the H0 mean of Z2 is 0.
    """
    days = []
    for var, cvar, w, x in windows:
        eps = 1e-9 * max(abs(var), 1.0)
        if severity_only:
            values = [(var + scale * (v - var)) / cvar for v in x if v > var + eps]
        else:
            values = [scale * v / cvar for v in x if scale * v > var + eps]
        p = len(values) / len(x)
        if smoothed and w > 0:
            values.append(var / cvar)  # index len(values) is hit when u*n falls in [m, m + w)
            p += w / len(x)
        days.append((p, len(x), values))
    return days


def simulate_days(days, rng, draws=DRAWS):
    """One uniform u per day: exceedance iff u < p, and then int(u*n) is uniform over the tail samples (exact)."""
    r, out = rng.random, []
    for _ in range(draws):
        total, count = 0.0, 0
        for p, n, values in days:
            u = r()
            if u < p:
                total += values[min(int(u * n), len(values) - 1)]
                count += 1
        out.append((total, count))
    return out


def simulate_gaussian(params, rng, draws=DRAWS):
    """H0 of the Gaussian forecast: probability 1 % a day, tail loss mu + sigma * inv_cdf(1 - .01 U)."""
    r, inv, out = rng.random, NORMAL.inv_cdf, []
    for _ in range(draws):
        total, count = 0.0, 0
        for mu, sigma, cvar in params:
            u = r()
            if u < 1 - ALPHA:
                total += (mu + sigma * inv(1 - max(u, 1e-300))) / cvar
                count += 1
        out.append((total, count))
    return out


def p_value(sims, observed):
    return (1 + sum(s <= observed + 1e-12 for s in sims)) / (len(sims) + 1)


def judge(sims, observed, horizon):
    """Z2 and Z1 (conditional on at least one exceedance) against simulated (sum, count) pairs."""
    z2 = sorted(1 - s / (horizon * (1 - ALPHA)) for s, _ in sims)
    z1 = sorted(1 - s / n for s, n in sims if n)
    out = {"null_mean_z2": sum(z2) / len(z2), "crit5_z2": z2[int(0.05 * len(z2))], "p_z2": p_value(z2, observed["z2"]),
           "null_mean_z1": sum(z1) / len(z1), "crit5_z1": z1[int(0.05 * len(z1))], "p_z1": None, "p_z1_same_n": None}
    if observed["z1"] is not None:
        out["p_z1"] = p_value(z1, observed["z1"])
        same = [1 - s / n for s, n in sims if n == observed["exceedances"]]  # null spread with as few points
        out["p_z1_same_n"] = p_value(same, observed["z1"])
    return out


def rescale_to_null(pairs):
    """pairs [(L/CVaR, VaR/CVaR)]: the common loss factor c whose Z2 is closest to 0, and the contributions."""
    target = len(pairs) * (1 - ALPHA)

    def contributions(c):
        return [c * a if c * a > b else 0.0 for a, b in pairs]

    low, high = 0.0, 1.0
    while sum(contributions(high)) < target and high < 1e6:
        high *= 2
    for _ in range(100):
        mid = (low + high) / 2
        if sum(contributions(mid)) < target:
            low = mid
        else:
            high = mid
    c = min((low, high), key=lambda f: abs(sum(contributions(f)) - target))
    x = contributions(c)
    return c, x, 1 - sum(x) / target


def bootstrap_sums(x, rng, block=None, draws=DRAWS):
    """Sums of len(x) resampled contributions: iid, or circular stationary blocks of mean length `block`."""
    n, r, out = len(x), rng.random, []
    if block is None:
        hits = [v for v in x if v]
        return [s for s, _ in simulate_days([(len(hits) / n, n, hits)] * n, rng, draws)]
    prefix = [0.0]
    for v in x + x:
        prefix.append(prefix[-1] + v)
    log_stay = math.log(1 - 1 / block)
    for _ in range(draws):
        total, left = 0.0, n
        while left:
            start, length = int(r() * n), min(1 + int(math.log(1 - r()) / log_stay), left)
            total += prefix[start + length] - prefix[start]
            left -= length
        out.append(total)
    return out


def bootstrap(obs, seed=SEED, draws=DRAWS):
    observed = statistics_of(obs)
    if observed["exceedances"] < MIN_POINTS:
        return {"note": f"not estimable: {observed['exceedances']} exceedances"}
    pairs = [(l / c, v / c) for l, v, c in obs]
    c, x, residual = rescale_to_null(pairs)
    raw = [l / cv if l > v else 0.0 for l, v, cv in obs]
    scale = len(obs) * (1 - ALPHA)
    out = {"loss_factor": c, "residual_z2": residual}
    for name, block in (("iid", None), ("block10", 10)):
        sims = sorted(1 - s / scale for s in bootstrap_sums(x, random.Random(seed), block, draws))
        out[name] = {"crit5": sims[int(0.05 * len(sims))], "p": p_value(sims, observed["z2"])}
        unimposed = [1 - s / scale for s in bootstrap_sums(raw, random.Random(seed), block, draws)]
        out[name]["p_unimposed"] = p_value(unimposed, observed["z2"])
    return out


def shortfall_tests(obs, windows, draws=DRAWS):
    """obs [(loss, var, cvar)] and windows [var_es(...)] of the same days."""
    observed = statistics_of(obs)
    horizon = len(obs)
    out = {"observed": observed}
    for name, smoothed in (("historical", False), ("historical_smoothed", True)):
        days = window_days(windows, smoothed=smoothed)
        out[name] = judge(simulate_days(days, random.Random(SEED), draws), observed, horizon)
        out[name]["analytic_null_mean_z2"] = 1 - sum(sum(v) / n for _, n, v in days) / (horizon * (1 - ALPHA))
    out["historical_smoothed"].pop("analytic_null_mean_z2")
    out["days_with_under_5_tail_points"] = sum(sum(v > w[0] for v in w[3]) < MIN_POINTS for w in windows)
    out["min_window"], out["max_window"] = min(len(w[3]) for w in windows), max(len(w[3]) for w in windows)
    crit = out["historical"]
    out["power"] = {}
    for kind, scale in [(kind, scale) for kind in ("scale", "severity only") for scale in POWER_SCALES]:
        days = window_days(windows, scale, severity_only=kind != "scale")
        sims = simulate_days(days, random.Random(SEED + 1), draws)
        z2 = [1 - s / (horizon * (1 - ALPHA)) for s, _ in sims]
        z1 = [1 - s / n for s, n in sims if n]
        out["power"][f"{kind} {scale}"] = {"z2": sum(z < crit["crit5_z2"] for z in z2) / len(z2),
                                    "z1": sum(z < crit["crit5_z1"] for z in z1) / len(z1),
                                    "mean_exceedances": sum(n for _, n in sims) / len(sims)}
    out["bootstrap"] = bootstrap(obs, draws=draws)
    return out


def gaussian_tests(obs, draws=DRAWS):
    """obs [(loss, gauss_var, gauss_cvar)]; mu and sigma are recovered from the two forecasts."""
    params = []
    for _, var, cvar in obs:
        sigma = (cvar - var) / (ES99 - Z99)
        params.append((var - sigma * Z99, sigma, cvar))
    observed = statistics_of(obs)
    result = judge(simulate_gaussian(params, random.Random(SEED), draws), observed, len(obs))
    return {"observed": observed, "historical": result, "bootstrap": bootstrap(obs, draws=draws)}


# ----- assembly -----
def build_windows(run, data, days):
    """Join daily_windows to the held days; reconcile with the log. Returns (rows, gaps) or raises ImportError."""
    from audit_cro_window import daily_windows

    by_time = {w["t"]: w for w in daily_windows(run, data)}
    rows, gaps = [], dict.fromkeys(("var99", "cvar99", "var99_rebuilt", "cvar99_rebuilt", "static_pnl",
                                    "actual_pnl"), 0.0)
    missing = 0
    for d in days:
        w = by_time.get(d["t"])
        if w is None or w["static_pnl"] is None:
            missing += 1
            continue
        est = var_es(w["losses"])  # the book's own dates (they differ from the joint ones when one coin is held)
        for key, mine, theirs in (("var99", d["var99"], w["var99"]), ("cvar99", d["cvar99"], w["cvar99"]),
                                  ("var99_rebuilt", d["var99"], est[0]), ("cvar99_rebuilt", d["cvar99"], est[1]),
                                  ("static_pnl", d["static"], w["static_pnl"]),
                                  ("actual_pnl", d["actual"], w["actual_pnl"])):
            gaps[key] = max(gaps[key], abs(mine - theirs))
        rows.append((d, est, w["gauss_var99"], w["gauss_cvar99"]))
    gaps["held_days_without_window"] = missing
    return rows, gaps


def analyse(runs, data, cash=None, draws=DRAWS):
    run = runs["01"]
    days = held_days(run)
    times = [d["t"] for d in days]
    reference = an.var_backtest(run)
    flags = {kind: [-d[kind] > d["var99"] for d in days] for kind in ("static", "actual")}
    for kind, f in flags.items():
        pof = reference[kind + "99"]["pof"]
        if (len(f), sum(f)) != (pof["n"], pof["exceedances"]):
            raise ValueError(f"held days do not reconcile with var_backtest for {kind}")
    counts = {kind: rolling_counts(f) for kind, f in flags.items()}
    out = {"held_days": len(days), "flat_days_excluded": reference["days_flat_excluded"],
           "days_without_next_row_excluded": reference["days_without_next_row_excluded"],
           "exceptions_total": {k: sum(f) for k, f in flags.items()},
           "basel": {"static, empirical VaR99": traffic_light(counts["static"], times),
                     "actual with fees, empirical VaR99": traffic_light(counts["actual"], times),
                     "larger of the two (MAR32 analogy, rule unverified)": traffic_light(
                         [max(a, b) for a, b in zip(counts["static"], counts["actual"])], times)}}
    if data is None:
        out["shortfall"] = "not computed: no --csv data"
        return out
    try:
        rows, gaps = build_windows(run, data, days)
    except ImportError as error:
        out["shortfall"] = f"not computed: {error}"
        return out
    out["reconciliation_max_gap_usdt"] = gaps
    if gaps["held_days_without_window"] or max(v for k, v in gaps.items() if k != "held_days_without_window") > 1e-4:
        out["shortfall"] = "not computed: windows do not reconcile with the risk log"
        return out
    gauss_flags = [-d["static"] > gv for d, _, gv, _ in rows]
    out["exceptions_total"]["gaussian"] = sum(gauss_flags)
    out["basel"]["static, Gaussian VaR99"] = traffic_light(rolling_counts(gauss_flags), times)
    obs = [(-d["static"], d["var99"], d["cvar99"]) for d, _, _, _ in rows]
    out["exceedance_days"] = [(iso(d["t"])[:10], loss / cvar) for (d, _, _, _), (loss, var, cvar) in zip(rows, obs)
                              if loss > var]
    out["shortfall"] = {"empirical": shortfall_tests(obs, [w for _, w, _, _ in rows], draws),
                        "gaussian": gaussian_tests([(-d["static"], v, c) for d, _, v, c in rows], draws)}
    return out


def markdown(result):
    out = [f"## Basel traffic light, 99 %, rolling {WIDTH} held days (analogy; dates are forecast dates)\n",
           f"Held days {result['held_days']}, flat days excluded {result['flat_days_excluded']}, "
           f"days without next row excluded {result['days_without_next_row_excluded']} (MAR32, unverified, would count "
           f"unavailable days as exceptions), exceptions "
           f"{result['exceptions_total']}. Windows overlap and are not independent.\n"]
    cols = ["windows", "non_overlapping", "Green", "Yellow", "Red", "max", "max_first_end", "max_last_end",
            "windows_at_max", "last", "last_zone", "last_window_calendar_days"]
    out.append(table(["series", *cols], [[name, *(fmt(s.get(c), 3) for c in cols)]
                                        for name, s in result["basel"].items()]))
    short = result["shortfall"]
    if isinstance(short, str):
        return "\n".join(out + [f"Acerbi-Szekely: {short}\n"])
    out.append(f"Reconciliation, largest gap (USDT): {result['reconciliation_max_gap_usdt']}\n")
    out.append("Exceedance days of the empirical forecast (date, L/CVaR): "
               + ", ".join(f"{d} {x:.2f}" for d, x in result["exceedance_days"]) + "\n")
    out.append("## Acerbi-Szekely, static clean P&L (10,000 draws, one-sided, seed 20261230)\n")
    cols = ["T", "exceedances", "expected", "z2", "z1", "mean_loss_over_cvar", "ratio_of_means", "z1_without_largest"]
    out.append(table(["forecast", *cols],
                     [[n, *(f"not estimable ({s['observed']['exceedances']})" if s["observed"][c] is None
                            else fmt(s["observed"][c], 3) for c in cols)] for n, s in short.items()]))
    cols = ["null_mean_z2", "crit5_z2", "p_z2", "null_mean_z1", "crit5_z1", "p_z1", "p_z1_same_n"]
    rows = [[f"{n} / {h}", *(fmt(s[h][c], 4) for c in cols)]
            for n, s in short.items() for h in ("historical", "historical_smoothed") if h in s]
    out.append(table(["forecast / H0", *cols], rows))
    e = short["empirical"]
    out.append(f"Analytic H0 mean of Z2 (strict inequality, fractional weight): "
               f"{e['historical']['analytic_null_mean_z2']:.4f}; window size {e['min_window']}-{e['max_window']}; days "
               f"with CVaR99 on fewer than 5 strict tail points {e['days_with_under_5_tail_points']} of "
               f"{e['observed']['T']}.\n")
    out.append("Bootstrap of L/CVaR (H0 imposed by one loss factor; blocks bridge flat days):\n")
    rows = []
    for name, s in short.items():
        b = s["bootstrap"]
        if "note" in b:
            rows.append([name, b["note"], *[""] * 5])
            continue
        rows += [[name, kind, fmt(b["loss_factor"], 4), fmt(b["residual_z2"], 4), fmt(b[kind]["crit5"], 4),
                  fmt(b[kind]["p"], 4), fmt(b[kind]["p_unimposed"], 4)] for kind in ("iid", "block10")]
    heads = ["forecast", "resampling", "loss factor", "residual Z2", "crit5", "p", "p without H0 (wrong)"]
    out.append(table(heads, rows))
    out.append("Power at 5 %; scale: losses times s; severity only: excess over VaR times s, same frequency:\n")
    out.append(table(["alternative", "power Z2", "power Z1", "mean exceedances"],
                     [[s, fmt(v["z2"], 3), fmt(v["z1"], 3), fmt(v["mean_exceedances"], 1)]
                      for s, v in e["power"].items()]))
    return "\n".join(out)


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("runs", nargs="+")
    p.add_argument("--csv", action="append", default=[])
    p.add_argument("--cash", help="accepted for a common command line; unused here")
    a = p.parse_args()
    runs = {r.run_id[:2]: r for r in (Run(pathlib.Path(folder)) for folder in a.runs)}
    run = runs.setdefault("01", Run(a.runs[0]))
    data = None
    if a.csv:
        data = Data(a.csv, sorted(set(run.assets) | {"BTC", "ETH"}), *window_of(run.config))
    print(markdown(analyse(runs, data)))


if __name__ == "__main__":
    main()
