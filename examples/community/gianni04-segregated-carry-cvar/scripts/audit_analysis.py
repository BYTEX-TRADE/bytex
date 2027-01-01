"""Risk forecasts against outcomes, performance against benchmarks, and the comparisons between runs."""
from bisect import bisect_right
from datetime import datetime, timezone
from decimal import Decimal

import audit_stats as st
from audit_io import DAY, HOUR, coin_of, iso, secs

MMR = 0.004  # first-tier maintenance rate of BTC and ETH


def var_backtest(run):
    """VaR forecast of row t against the next calendar day. PRIMARY: static target position, no costs."""
    rows = [(secs(r["time"]), r) for r in run.risk]
    by_time = dict(rows)
    first, last = rows[0][0], rows[-1][0]
    series = {k: [] for k in ("static95", "static99", "actual95", "actual99")}
    tail = {"static": ([], []), "actual": ([], [])}
    flat = missing = 0
    for t in range(first, last + 1, DAY):
        row, nxt = by_time.get(t), by_time.get(t + DAY)
        target = {c: float(row[f"{c}_target_qty"]) for c in run.assets} if row else {}
        if row is None or nxt is None or not any(target.values()):
            if row is not None and nxt is not None:
                flat += 1
            else:
                missing += 1
            for s in series.values():
                s.append(None)
            continue
        static = 0.0
        for c in run.assets:
            q, s0, p0 = target[c], float(row[f"{c}_spot_px"]), float(row[f"{c}_perp_px"])
            static += q * ((float(nxt[f"{c}_spot_px"]) - s0) - (float(nxt[f"{c}_perp_px"]) - p0))
            if run.funding_settled:  # the logged rate sum is the signal copy, non-zero even in the placebo
                static += q * s0 * float(nxt[f"{c}_funding_24h"])
        pnl = {"static": static, "actual": float(Decimal(nxt["equity"]) - Decimal(row["equity"]))}
        for kind, value in pnl.items():
            series[kind + "95"].append(-value > float(row["var95"]))
            series[kind + "99"].append(-value > float(row["var99"]))
            if -value > float(row["var99"]):
                tail[kind][0].append(-value)
                tail[kind][1].append(float(row["cvar99"]))
    return {"days_flat_excluded": flat, "days_without_next_row_excluded": missing,
            **{name: st.coverage(flags, 0.05 if name.endswith("95") else 0.01) for name, flags in series.items()},
            "es99_static": st.severity(*tail["static"]), "es99_actual": st.severity(*tail["actual"]),
            "es95": "not computable: the risk log has no CVaR95"}


def levels_at(series, times):
    """Last value at or before each time of a sorted [(t, v)]."""
    keys = [t for t, _ in series]
    return [series[max(bisect_right(keys, t) - 1, 0)][1] for t in times]


def stats_of(daily_t, daily_v, hourly_v):
    returns = [b / a - 1 for a, b in zip(daily_v, daily_v[1:])]
    years = (daily_t[-1] - daily_t[0]) / DAY / 365.25
    total = daily_v[-1] / daily_v[0] - 1
    dd = st.max_drawdown(hourly_v)
    cagr = (1 + total) ** (1 / years) - 1 if years > 0 else 0.0
    return {"net_return": total, "cagr": cagr, "max_dd": dd, "calmar": cagr / dd if dd > 0 else None,
            "sharpe_252": st.sharpe(returns, 252), "sharpe_365": st.sharpe(returns, 365),
            "sortino_252": st.sortino(returns, 252), "sortino_365": st.sortino(returns, 365), "days": len(returns)}


def daily_points(run):
    """Equity at each 00:00 from the first risk row (first eligible trading day), plus the final point."""
    start = secs(run.risk[0]["time"])
    curve = [(t, float(e)) for t, e in run.equity if t >= start]
    days = [(t, e) for t, e in curve if t % DAY == 0]
    if curve[-1][0] != days[-1][0]:
        days.append(curve[-1])
    return days, curve


def performance(run, data):
    """Strategy and buy-and-hold on the same dates, full sample and per calendar year."""
    days, curve = daily_points(run)
    start = days[0][0]
    books = {"strategy": curve}
    if data:
        prices = {c: sorted((t, float(b[3])) for t, b in data.bars[c, "spot"].items()) for c in ("BTC", "ETH") if (c, "spot") in data.bars}
        sampling = "hourly"
    else:
        prices = {c: [(secs(r["time"]), float(r[f"{c}_spot_px"])) for r in run.risk] for c in run.assets}
        sampling = "daily (risk log)"
    hours = [t for t, _ in curve]
    for coin, series in prices.items():
        level = levels_at(series, hours)
        books[coin + " buy-and-hold"] = [(t, v / level[0]) for t, v in zip(hours, level)]
    if len(prices) == 2:
        a, b = (books[c + " buy-and-hold"] for c in ("BTC", "ETH"))
        books["50/50 buy-and-hold"] = [(t, (x + y) / 2) for (t, x), (_, y) in zip(a, b)]
    day_t = [t for t, _ in days]
    out = {"benchmark_sampling": sampling, "strategy_drawdown_sampling": "hourly", "books": {}}
    years = sorted({datetime.fromtimestamp(t, timezone.utc).year for t in day_t[:-1]})
    for name, book in books.items():
        values = levels_at(book, day_t)
        entry = {"full": stats_of(day_t, values, [v for _, v in book])}
        for year in years:
            low, high = secs(f"{year}-01-01T00:00:00"), secs(f"{year + 1}-01-01T00:00:00")
            picked = [(t, v) for t, v in zip(day_t, values) if low <= t <= high]
            if len(picked) > 2:
                entry[str(year)] = stats_of([t for t, _ in picked], [v for _, v in picked],
                                            [v for t, v in book if low <= t <= high])
        out["books"][name] = entry
    return out


def returns_of(run):
    days, _ = daily_points(run)
    return [b / a - 1 for (_, a), (_, b) in zip(days, days[1:])]


def custody(baseline, unified):
    """Cost of segregated custody: per unit of equity, and per unit of average notional."""
    out = {}
    for name, run in (("segregated", baseline), ("unified", unified)):
        days, _ = daily_points(run)
        years = (days[-1][0] - days[0][0]) / DAY / 365.25
        pnl = days[-1][1] - days[0][1]
        notional = sum(float(r["notional"]) for r in run.risk) / len(run.risk)
        out[name] = {"pnl": pnl, "years": years, "average_notional": notional,
                     "bps_per_year_of_start_equity": pnl / days[0][1] / years * 1e4,
                     "bps_per_year_of_average_notional": pnl / notional / years * 1e4 if notional else None}
    s, u = out["segregated"], out["unified"]
    out["haircut_bps_per_year_of_equity"] = u["bps_per_year_of_start_equity"] - s["bps_per_year_of_start_equity"]
    out["haircut_bps_per_year_at_identical_notional"] = u["bps_per_year_of_average_notional"] - s["bps_per_year_of_average_notional"]
    return out


def false_liquidation_bound(run, data):
    """A unified book can be falsely liquidated only by a one-bar move of about equity / leg notional - MMR."""
    held, fills, i = {}, sorted(run.fills, key=lambda f: f["t"]), 0
    worst_move, tightest, violations, hours = 0.0, None, [], 0
    previous = None
    for t, equity in run.equity:
        if previous is not None:
            qty, level = previous
            notional, move = 0.0, 0.0
            for c in run.assets:
                q = abs(float(qty.get((c, "perp"), 0)))
                if not q:
                    continue
                for kind in ("spot", "perp"):
                    bar, before = data.bars[c, kind].get(t), data.bars[c, kind].get(t - HOUR)
                    if bar:
                        base = float(before[3] if before else bar[0])
                        move = max(move, float(bar[1]) / base - 1, 1 - float(bar[2]) / base)
                        if kind == "perp":
                            notional += q * base
            if notional:
                bound = level / notional - MMR
                hours += 1
                worst_move = max(worst_move, move)
                tightest = bound if tightest is None else min(tightest, bound)
                if move >= bound:
                    violations.append(iso(t))
        while i < len(fills) and fills[i]["t"] <= t:
            f = fills[i]
            key = coin_of(f["market"])
            held[key] = held.get(key, Decimal(0)) + (f["qty"] if f["side"] == "Buy" else -f["qty"])
            i += 1
        previous = (dict(held), float(equity))
    return {"hours_held": hours, "max_one_bar_move": worst_move, "min_bound": tightest, "violations": violations[:5],
            "violation_count": len(violations)}


def ablation_table(baseline, naive):
    out = {}
    for name, run in (("01", baseline), ("02", naive)):
        buffers = [float(r["buffer"]) for r in run.risk if r["buffer"]]
        days, curve = daily_points(run)
        out[name] = {"liquidations": len(run.result.get("liquidations") or []),
                     "min_buffer_daily_snapshot": min(buffers) if buffers else None,
                     "net_pnl": days[-1][1] - days[0][1], "max_dd_hourly": st.max_drawdown([e for _, e in curve]),
                     "lar_trims": sum(e["type"] == "lar_trim" for e in run.events)}
    return out
