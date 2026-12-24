#!/usr/bin/env python3
"""Liquidity-refill (Amihud price-impact normalization) strategy — Python sanity backtest.

Mirrors strategy.json node-for-node:
  roc1      = ind.roc(period=1)                       [%]
  impact    = roc1^2 / (volume * close)               [ind.math x3; squared Amihud-style
                                                       price impact per USDT traded]
  impactZ   = ind.zscore(impact, period=ZPERIOD)
  volumeZ   = ind.zscore(volume, period=ZPERIOD)
  shock     = impactZ > SHOCK_Z and roc1 < 0          [cond.compare x2 + cond.all]
  armed     = flow.latch(set=shock, reset=cond.time.afterBars(shock, ARM_BARS))
  regime    = close > ind.sma(SMA_PERIOD)   [structural gate: refill longs only
                                             above the 60-day mean, no falling knives]
  (entry conditions nest two cond.all nodes: a-d each)
  entry     = armed and impactZ < NORMAL_Z and volumeZ > VOL_Z and regime
              and risk.cooldown ok
  buy       = act.order market, onlyWhenFlat, sizing riskPercent=1, maxPercentOfBalance=25,
              stop input = close - STOP_ATR * ATR(14)
  protect   = risk.exit stop=entry- STOP_ATR*ATR, target=TARGET_R R, no trail,
              timeStopBars=TIME_STOP; cooldown 12 bars after a losing close.

Execution model (conservative, stated in README): signal on bar close, fill at
next bar open; stop/target checked intrabar from the entry bar on, stop first
if both are touched; time stop exits at the close of bar entry+TIME_STOP;
fee 0.1% per side on notional. One position at a time, long-only spot.
"""
import csv, io, json, math, os, statistics, sys, zipfile
from datetime import datetime, timezone

DATA = os.path.join(os.path.dirname(os.path.abspath(__file__)), "data")
FEE = 0.001
START = 100_000.0

DEFAULT = dict(zperiod=180, shock_z=2.0, normal_z=0.0, vol_z=0.0, arm_bars=12,
               sma_period=360,
               stop_atr=2.0, target_r=2.0, time_stop=42, cooldown=12,
               risk_pct=1.0, max_pct_balance=25.0)


def load_bars():
    bars = []
    for fn in sorted(os.listdir(DATA)):
        if not fn.endswith(".zip"):
            continue
        with zipfile.ZipFile(os.path.join(DATA, fn)) as z:
            name = z.namelist()[0]
            text = z.read(name).decode()
        for row in csv.reader(io.StringIO(text)):
            if not row or not row[0].isdigit():
                continue  # header in newer archives
            ts = int(row[0])
            if ts > 10**15:  # microseconds in 2025 archives
                ts //= 1000
            bars.append(dict(ts=ts, open=float(row[1]), high=float(row[2]),
                             low=float(row[3]), close=float(row[4]), volume=float(row[5])))
    bars.sort(key=lambda b: b["ts"])
    # de-duplicate / sanity
    out, seen = [], set()
    for b in bars:
        if b["ts"] not in seen:
            seen.add(b["ts"]); out.append(b)
    return out


def zscore_series(values, period):
    """Same as ind.zscore: rolling mean and population sd (variance / Count,
    confirmed from RollingWindow.StandardDeviation source) over the full window."""
    out = [None] * len(values)
    for i in range(len(values)):
        if i + 1 < period:
            continue
        w = values[i + 1 - period:i + 1]
        if any(v is None for v in w):
            continue
        mu = sum(w) / period
        sd = math.sqrt(sum((v - mu) ** 2 for v in w) / period)
        out[i] = 0.0 if sd == 0 else (values[i] - mu) / sd
    return out


def atr_series(bars, period=14):
    """Exact Bytex AverageTrueRange recurrence (read from source, not run):
    value += (trueRange - value) / min(count, period), first bar TR = high-low."""
    out = [None] * len(bars)
    value = 0.0
    for i, b in enumerate(bars):
        if i == 0:
            tr = b["high"] - b["low"]
        else:
            pc = bars[i - 1]["close"]
            tr = max(b["high"] - b["low"], abs(b["high"] - pc), abs(b["low"] - pc))
        value += (tr - value) / min(i + 1, period)
        if i + 1 >= period:
            out[i] = value
    return out


def run(bars, p, year=None):
    n = len(bars)
    roc = [None] + [(bars[i]["close"] / bars[i - 1]["close"] - 1) * 100 for i in range(1, n)]
    impact = [None if roc[i] is None or bars[i]["volume"] <= 0
              else roc[i] ** 2 / (bars[i]["volume"] * bars[i]["close"]) for i in range(n)]
    iz = zscore_series([v if v is not None else 0.0 for v in impact], p["zperiod"])
    vz = zscore_series([b["volume"] for b in bars], p["zperiod"])
    atr = atr_series(bars)
    sp = p['sma_period']
    sma = [None]*n
    csum = 0.0
    for i in range(n):
        csum += bars[i]['close']
        if i >= sp: csum -= bars[i-sp]['close']
        if i+1 >= sp: sma[i] = csum/sp

    equity = START
    peak = START
    max_dd = 0.0
    trades = []
    pos = None          # dict(entry_i, entry, qty, stop, target, risk_usdt)
    armed_until = -1    # latch: shock bar + arm_bars (afterBars reset)
    cooldown_until = -1
    eq_curve = []

    def in_year(i):
        return year is None or datetime.fromtimestamp(bars[i]["ts"] / 1000, timezone.utc).year == year

    for i in range(n):
        b = bars[i]
        # --- manage open position intrabar (stop first) ---
        if pos is not None:
            exit_price = reason = None
            if b["low"] <= pos["stop"]:
                exit_price, reason = min(pos["stop"], b["open"]), "stop"
            elif b["high"] >= pos["target"]:
                exit_price, reason = max(pos["target"], b["open"]), "target"
            elif i - pos["entry_i"] >= p["time_stop"]:
                exit_price, reason = b["close"], "time"
            if exit_price is not None:
                proceeds = pos["qty"] * exit_price * (1 - FEE)
                pnl = proceeds - pos["cost"]
                equity += proceeds
                trades.append(dict(entry_ts=pos["entry_ts"], exit_ts=b["ts"],
                                   entry=pos["entry"], exit=exit_price, reason=reason,
                                   pnl=pnl, r=pnl / pos["risk_usdt"] if pos["risk_usdt"] else 0,
                                   bars=i - pos["entry_i"]))
                if pnl < 0:
                    cooldown_until = i + p["cooldown"]
                pos = None
        # --- signal on close, fill next open ---
        shock = (iz[i] is not None and roc[i] is not None
                 and iz[i] > p["shock_z"] and roc[i] < 0)
        if shock:
            armed_until = i + p["arm_bars"]
        armed = i <= armed_until and not shock
        signal = (pos is None and armed and iz[i] is not None and vz[i] is not None
                  and atr[i] is not None and iz[i] < p["normal_z"] and vz[i] > p["vol_z"]
                  and sma[i] is not None and bars[i]['close'] > sma[i]
                  and i > cooldown_until and i + 1 < n and in_year(i + 1))
        if signal:
            entry = bars[i + 1]["open"]
            stop = entry - p["stop_atr"] * atr[i]
            if stop > 0 and entry > stop:
                risk_usdt = equity * p["risk_pct"] / 100
                qty = min(risk_usdt / (entry - stop),
                          equity * p["max_pct_balance"] / 100 / entry)
                cost = qty * entry * (1 + FEE)
                if cost <= equity:
                    equity -= cost
                    pos = dict(entry_i=i + 1, entry_ts=bars[i + 1]["ts"], entry=entry,
                               qty=qty, stop=stop, cost=cost, risk_usdt=risk_usdt,
                               target=entry + p["target_r"] * (entry - stop))
                    armed_until = -1  # latch resets on phase re-entry after close
        mark = equity + (pos["qty"] * b["close"] if pos else 0)
        peak = max(peak, mark)
        max_dd = max(max_dd, (peak - mark) / peak * 100 if peak else 0)
        eq_curve.append(mark)

    if pos is not None:  # mark-to-market close at final bar, fee applied
        proceeds = pos["qty"] * bars[-1]["close"] * (1 - FEE)
        pnl = proceeds - pos["cost"]
        equity += proceeds
        trades.append(dict(entry_ts=pos["entry_ts"], exit_ts=bars[-1]["ts"],
                           entry=pos["entry"], exit=bars[-1]["close"], reason="end",
                           pnl=pnl, r=pnl / pos["risk_usdt"] if pos["risk_usdt"] else 0,
                           bars=n - 1 - pos["entry_i"]))

    wins = [t for t in trades if t["pnl"] > 0]
    losses = [t for t in trades if t["pnl"] <= 0]
    gross_w = sum(t["pnl"] for t in wins)
    gross_l = -sum(t["pnl"] for t in losses)
    # worst rolling 30-day (180-bar) equity change
    worst30 = min((eq_curve[i] / eq_curve[i - 180] - 1) * 100
                  for i in range(180, len(eq_curve))) if len(eq_curve) > 180 else None
    return dict(
        trades=len(trades),
        win_rate_pct=round(100 * len(wins) / len(trades), 1) if trades else None,
        pnl_pct=round((equity / START - 1) * 100, 2),
        final_usdt=round(equity, 2),
        max_drawdown_pct=round(max_dd, 2),
        profit_factor=round(gross_w / gross_l, 3) if gross_l else None,
        avg_r=round(statistics.mean([t["r"] for t in trades]), 3) if trades else None,
        worst_30d_pct=round(worst30, 2) if worst30 is not None else None,
        exits={r: sum(1 for t in trades if t["reason"] == r)
               for r in ("stop", "target", "time", "end")},
        trade_list=trades,
    )


def main():
    bars = load_bars()
    print(f"bars={len(bars)} {datetime.fromtimestamp(bars[0]['ts']/1000, timezone.utc)}"
          f" .. {datetime.fromtimestamp(bars[-1]['ts']/1000, timezone.utc)}")
    p = dict(DEFAULT)
    full = run(bars, p)
    print("FULL ", {k: v for k, v in full.items() if k != "trade_list"})
    years = {}
    for y in (2023, 2024, 2025):
        # fresh equity each year; signals only enter in that year, indicators use full history
        r = run(bars, p, year=y)
        years[y] = {k: v for k, v in r.items() if k != "trade_list"}
        print(y, years[y])
    # sensitivity: one parameter at a time around the chosen point
    sens = {}
    for key, vals in dict(shock_z=[1.5, 2.5], normal_z=[-0.5, 0.5], vol_z=[-0.5, 0.5],
                          arm_bars=[6, 18], stop_atr=[1.5, 2.5], target_r=[1.5, 2.5],
                          zperiod=[120, 240], time_stop=[30, 60], sma_period=[270, 450]).items():
        sens[key] = {}
        for v in vals:
            q = dict(p); q[key] = v
            r = run(bars, q)
            sens[key][str(v)] = dict(trades=r["trades"], pnl_pct=r["pnl_pct"],
                                     max_drawdown_pct=r["max_drawdown_pct"],
                                     profit_factor=r["profit_factor"])
        print("SENS", key, sens[key])
    out = dict(params=p, bars=len(bars),
               period=[datetime.fromtimestamp(bars[0]["ts"] / 1000, timezone.utc).isoformat(),
                       datetime.fromtimestamp(bars[-1]["ts"] / 1000, timezone.utc).isoformat()],
               full={k: v for k, v in full.items() if k != "trade_list"},
               by_year={str(y): years[y] for y in years}, sensitivity=sens,
               trades=[dict(t, entry_ts=datetime.fromtimestamp(t["entry_ts"] / 1000, timezone.utc).isoformat(),
                            exit_ts=datetime.fromtimestamp(t["exit_ts"] / 1000, timezone.utc).isoformat())
                       for t in full["trade_list"]])
    with open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "results-python.json"), "w") as f:
        json.dump(out, f, indent=2)
    print("wrote results-python.json")


if __name__ == "__main__":
    main()
