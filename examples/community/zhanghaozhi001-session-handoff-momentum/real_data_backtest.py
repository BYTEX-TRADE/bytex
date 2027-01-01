#!/usr/bin/env python3
"""Supplementary real-data validation for Session-handoff momentum.

Fetches public BTCUSDT 15m klines from Binance's public data API
(data-api.binance.vision, no key) and runs a Python replica of the
strategy document scaled from 1m to 15m bars:
  window 180m -> 12 bars after boundary; EMA720m -> EMA48;
  ROC240m -> ROC16; ATR60m -> ATR4; time stop 480m -> 32 bars.
This does NOT replace the Engine result.json; it tests whether the
idea survives real data, placebo session boundaries, a no-drift
synthetic control, parameter sensitivity and fee variants.
"""
import json, math, random, statistics, urllib.request
from datetime import datetime, timezone

START = int(datetime(2025, 1, 1, tzinfo=timezone.utc).timestamp() * 1000)
END = int(datetime(2027, 1, 1, tzinfo=timezone.utc).timestamp() * 1000)
CACHE = "/tmp/btcusdt-15m-2025-2026.json"


def fetch():
    try:
        return json.load(open(CACHE))
    except Exception:
        pass
    bars, t = [], START
    while t < END:
        u = (f"https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT"
             f"&interval=15m&startTime={t}&endTime={END}&limit=1000")
        rows = json.load(urllib.request.urlopen(u, timeout=30))
        if not rows:
            break
        bars += [{"t": r[0], "o": float(r[1]), "h": float(r[2]),
                  "l": float(r[3]), "c": float(r[4])} for r in rows]
        t = rows[-1][0] + 900_000
    json.dump(bars, open(CACHE, "w"))
    return bars


def indicators(bars, ema_p, roc_p, atr_p):
    closes = [b["c"] for b in bars]
    ema, k = [], 2 / (ema_p + 1)
    for i, c in enumerate(closes):
        ema.append(c if i == 0 else c * k + ema[-1] * (1 - k))
    atr = [0.0] * len(bars)
    for i in range(1, len(bars)):
        tr = max(bars[i]["h"] - bars[i]["l"],
                 abs(bars[i]["h"] - closes[i - 1]),
                 abs(bars[i]["l"] - closes[i - 1]))
        atr[i] = tr if i == 1 else (atr[i - 1] * (atr_p - 1) + tr) / atr_p
    roc = [0.0] * len(bars)
    for i in range(roc_p, len(bars)):
        roc[i] = (closes[i] / closes[i - roc_p] - 1) * 100
    return ema, roc, atr


def run(bars, boundary_h=7, window=12, ema_p=48, roc_p=16, roc_thr=0.3,
        atr_p=4, min_atr_ratio=0.0005, size_pct=25.0, stop_pct=0.6,
        target_r=1.5, fee=0.001, time_stop=32, equity0=1_000_000.0):
    ema, roc, atr = indicators(bars, ema_p, roc_p, atr_p)
    eq, peak, maxdd = equity0, equity0, 0.0
    pos = None
    trades, fees_total = [], 0.0
    warm = max(ema_p * 3, roc_p + 1)
    for i, b in enumerate(bars):
        if pos:
            stop, target = pos["stop"], pos["target"]
            exit_px = None
            if b["l"] <= stop:
                exit_px = stop
            elif b["h"] >= target:
                exit_px = target
            elif i - pos["i"] >= time_stop:
                exit_px = b["c"]
            if exit_px is None and b["h"] >= pos["entry"] * (1 + stop_pct / 100):
                pos["stop"] = pos["entry"]  # breakeven trail after +1R
            if exit_px is not None:
                notional = pos["qty"] * exit_px
                f = notional * fee
                pnl = pos["qty"] * (exit_px - pos["entry"]) - pos["fee_in"] - f
                eq += pnl
                fees_total += f
                trades.append(pnl)
                pos = None
        if pos is None and i >= warm:
            mins = (b["t"] // 60000) % 1440
            since = (mins - boundary_h * 60) % 1440
            if (since < window * 15 and b["c"] > ema[i] and roc[i] > roc_thr
                    and atr[i] / ema[i] > min_atr_ratio):
                notional = eq * size_pct / 100
                qty = notional / b["c"]
                f = notional * fee
                pos = {"i": i, "entry": b["c"], "qty": qty, "fee_in": f,
                       "stop": b["c"] * (1 - stop_pct / 100),
                       "target": b["c"] * (1 + stop_pct * target_r / 100)}
                fees_total += f
        peak = max(peak, eq)
        maxdd = max(maxdd, peak - eq)
    wins = [t for t in trades if t > 0]
    losses = [t for t in trades if t <= 0]
    return {
        "trades": len(trades),
        "win_rate_pct": round(100 * len(wins) / len(trades), 1) if trades else None,
        "net_pnl_usdt": round(eq - equity0, 2),
        "return_pct": round(100 * (eq / equity0 - 1), 3),
        "fees_usdt": round(fees_total, 2),
        "fees_over_abs_net_pnl": (round(fees_total / abs(eq - equity0), 3)
                                  if abs(eq - equity0) > 1 else None),
        "max_drawdown_usdt": round(maxdd, 2),
        "profit_factor": (round(sum(wins) / abs(sum(losses)), 3)
                          if losses and sum(losses) != 0 else None),
        "expectancy_usdt": round(statistics.mean(trades), 2) if trades else None,
    }


def synthetic(seed, drift_bias, n=60000):
    """Replica of Engine sample generator shape at 1m, scaled params /15."""
    rnd = random.Random(seed)
    price, bars = 50000.0, []
    t0 = int(datetime(2025, 1, 1, tzinfo=timezone.utc).timestamp() * 1000)
    for i in range(n // 15):
        o = price
        hi = lo = price
        for _ in range(15):
            price += (rnd.random() - drift_bias) * price * 0.002
            hi, lo = max(hi, price), min(lo, price)
        bars.append({"t": t0 + i * 900000, "o": o, "h": hi, "l": lo, "c": price})
    return bars


def main():
    bars = fetch()
    out = {"source": "Binance public data-api.binance.vision BTCUSDT 15m klines",
           "bars": len(bars),
           "period": [datetime.fromtimestamp(bars[0]["t"] / 1000, timezone.utc).isoformat(),
                      datetime.fromtimestamp(bars[-1]["t"] / 1000, timezone.utc).isoformat()],
           "buy_hold_return_pct": round(100 * (bars[-1]["c"] / bars[0]["c"] - 1), 2)}
    out["base_real"] = run(bars)
    # split-half stability
    half = len(bars) // 2
    out["real_first_half"] = run(bars[:half])
    out["real_second_half"] = run(bars[half:])
    # placebo boundaries: same rules, wrong session
    out["placebo_boundaries"] = {f"{h:02d}:00UTC": run(bars, boundary_h=h)
                                 for h in (1, 7, 13, 19)}
    out["all_day_no_gate"] = run(bars, window=96)
    # no-drift control vs drift replica, 5 seeds each
    for label, bias in (("synthetic_drift_0.48", 0.48), ("synthetic_nodrift_0.50", 0.50),
                        ("synthetic_antidrift_0.52", 0.52)):
        rs = [run(synthetic(s, bias)) for s in (7, 11, 13, 17, 19)]
        out[label] = {"seeds_net_pnl": [r["net_pnl_usdt"] for r in rs],
                      "mean_net_pnl": round(statistics.mean(r["net_pnl_usdt"] for r in rs), 2),
                      "mean_trades": round(statistics.mean(r["trades"] for r in rs), 1)}
    # fee variants on real data (experiment, not a claim of available rates)
    out["fee_variants_real"] = {f"fee_{f}": run(bars, fee=f)
                                for f in (0.001, 0.0005, 0.0002, 0.0)}
    # selectivity variants aimed at fee share: fewer, stronger entries
    out["selectivity_real"] = {
        "roc_0.6": run(bars, roc_thr=0.6),
        "roc_1.0": run(bars, roc_thr=1.0),
        "window_120m": run(bars, window=8),
        "window_120m_roc_0.6": run(bars, window=8, roc_thr=0.6),
        "target_2R": run(bars, target_r=2.0),
        "stop_0.8_target_1.5R": run(bars, stop_pct=0.8),
    }
    # sensitivity grid
    grid = {}
    for roc_thr in (0.0, 0.3, 0.6, 1.0):
        for window in (8, 12, 16):
            r = run(bars, roc_thr=roc_thr, window=window)
            grid[f"roc{roc_thr}_win{window*15}m"] = {
                "trades": r["trades"], "net": r["net_pnl_usdt"],
                "fees": r["fees_usdt"], "pf": r["profit_factor"]}
    out["sensitivity_roc_x_window"] = grid
    print(json.dumps(out, indent=1))
    json.dump(out, open("evidence/real-data-backtest-20270102.json", "w"), indent=1)


if __name__ == "__main__":
    main()
