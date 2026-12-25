#!/usr/bin/env python3
"""Independent (non-engine) sanity check for the squeeze-release strategy.

This is NOT a Bytex engine backtest and its numbers must not be quoted as
engine results. It re-implements the documented rules in plain Python so a
reviewer can see the logic trades sensibly on real bars before the engine
run replaces result.json. Differences from the engine: fills at the signal
bar close, stop checked before target inside a bar, flat 0.1% fee per side,
no slippage/partial fills, daily-loss gate approximated on realised PnL.

Usage: python3 independent_check.py <dir-with-BTCUSDT-4h-YYYY-MM.zip>
"""
import csv
import io
import json
import math
import sys
import zipfile
from datetime import datetime, timezone
from pathlib import Path


def load_bars(folder):
    bars = []
    for path in sorted(Path(folder).glob("BTCUSDT-4h-*.zip")):
        with zipfile.ZipFile(path) as z:
            name = z.namelist()[0]
            text = z.read(name).decode()
        for row in csv.reader(io.StringIO(text)):
            if not row or not row[0].isdigit():
                continue  # header row in some archives
            ts = int(row[0])
            # Binance switched monthly archives from ms to us timestamps.
            ts_ms = ts // 1000 if ts > 10**14 else ts
            bars.append({
                "ts": ts_ms,
                "open": float(row[1]), "high": float(row[2]),
                "low": float(row[3]), "close": float(row[4]),
                "volume": float(row[5]),
            })
    bars.sort(key=lambda b: b["ts"])
    dedup = {b["ts"]: b for b in bars}
    return [dedup[k] for k in sorted(dedup)]


def indicators(bars, bb_period=20, bb_k=2.0, kc_period=20, kc_k=1.5,
               kc_atr=10, atr_period=14, adx_period=14):
    n = len(bars)
    typ = [(b["high"] + b["low"] + b["close"]) / 3 for b in bars]
    bb_up = [None] * n
    bb_mid = [None] * n
    bb_low = [None] * n
    for i in range(bb_period - 1, n):
        w = typ[i - bb_period + 1:i + 1]
        mid = sum(w) / bb_period
        sd = math.sqrt(sum((x - mid) ** 2 for x in w) / bb_period)
        bb_mid[i] = mid
        bb_up[i] = mid + bb_k * sd
        bb_low[i] = mid - bb_k * sd

    def atr_series(period):
        out = [None] * n
        val = 0.0
        for i, b in enumerate(bars):
            if i == 0:
                tr = b["high"] - b["low"]
            else:
                pc = bars[i - 1]["close"]
                tr = max(b["high"] - b["low"], abs(b["high"] - pc),
                         abs(b["low"] - pc))
            val += (tr - val) / min(i + 1, period)  # engine ATR smoothing
            if i + 1 >= period:
                out[i] = val
        return out

    atr = atr_series(atr_period)
    kc_atr_series = atr_series(kc_atr)
    kc_up = [None] * n
    kc_low = [None] * n
    ema = None
    alpha = 2 / (kc_period + 1)
    for i, t in enumerate(typ):
        ema = t if ema is None else alpha * t + (1 - alpha) * ema
        if i + 1 >= kc_period and kc_atr_series[i] is not None:
            kc_up[i] = ema + kc_k * kc_atr_series[i]
            kc_low[i] = ema - kc_k * kc_atr_series[i]

    # Wilder ADX / +DI / -DI
    adx = [None] * n
    plus_di = [None] * n
    minus_di = [None] * n
    p = adx_period
    tr_s = plus_s = minus_s = 0.0
    dx_hist = []
    adx_val = None
    for i in range(1, n):
        b, prev = bars[i], bars[i - 1]
        up = b["high"] - prev["high"]
        down = prev["low"] - b["low"]
        plus_dm = up if up > down and up > 0 else 0.0
        minus_dm = down if down > up and down > 0 else 0.0
        tr = max(b["high"] - b["low"], abs(b["high"] - prev["close"]),
                 abs(b["low"] - prev["close"]))
        if i <= p:
            tr_s += tr
            plus_s += plus_dm
            minus_s += minus_dm
            if i < p:
                continue
        else:
            tr_s = tr_s - tr_s / p + tr
            plus_s = plus_s - plus_s / p + plus_dm
            minus_s = minus_s - minus_s / p + minus_dm
        if tr_s == 0:
            continue
        pdi = 100 * plus_s / tr_s
        mdi = 100 * minus_s / tr_s
        plus_di[i], minus_di[i] = pdi, mdi
        dx = 100 * abs(pdi - mdi) / (pdi + mdi) if (pdi + mdi) else 0.0
        if adx_val is None:
            dx_hist.append(dx)
            if len(dx_hist) == p:
                adx_val = sum(dx_hist) / p
                adx[i] = adx_val
        else:
            adx_val = (adx_val * (p - 1) + dx) / p
            adx[i] = adx_val
    return bb_up, bb_mid, bb_low, kc_up, kc_low, atr, adx, plus_di, minus_di


def run(bars, squeeze_bars=6, adx_min=20.0, stop_atr=2.0, target_r=2.0,
        trail_atr=2.0, time_stop=60, cooldown=12, size_pct=25.0,
        fee=0.001, start_balance=100_000.0):
    bb_up, bb_mid, bb_low, kc_up, kc_low, atr, adx, pdi, mdi = indicators(bars)
    balance = start_balance
    peak = balance
    max_dd = 0.0
    fees = 0.0
    trades = []
    latch = False
    squeeze_run = 0
    cooldown_until = -1
    pos = None
    day = None
    day_pnl = 0.0
    day_start_balance = balance

    for i, b in enumerate(bars):
        d = datetime.fromtimestamp(b["ts"] / 1000, tz=timezone.utc).date()
        if d != day:
            day, day_pnl, day_start_balance = d, 0.0, balance

        # --- manage open position (stop before target inside the bar) ---
        if pos is not None:
            exit_price = reason = None
            if b["low"] <= pos["stop"]:
                exit_price, reason = pos["stop"], "stop"
            elif b["high"] >= pos["target"]:
                exit_price, reason = pos["target"], "target"
            elif i - pos["entry_i"] >= time_stop:
                exit_price, reason = b["close"], "time"
            if exit_price is not None:
                proceeds = pos["qty"] * exit_price
                f = proceeds * fee
                fees += f
                pnl = proceeds - f - pos["cost"]
                balance += proceeds - f
                day_pnl += pnl
                trades.append({
                    "entry_time": pos["entry_time"], "exit_time": d.isoformat(),
                    "entry": round(pos["entry"], 2),
                    "exit": round(exit_price, 2), "reason": reason,
                    "pnl_usdt": round(pnl, 2),
                })
                if pnl < 0:
                    cooldown_until = i + cooldown
                pos = None
            else:
                r = pos["risk"]
                if b["close"] >= pos["entry"] + r and atr[i]:
                    pos["stop"] = max(pos["stop"], b["close"] - trail_atr * atr[i])

        # --- squeeze latch ---
        if None not in (bb_up[i], bb_low[i], kc_up[i], kc_low[i]):
            squeezed = bb_up[i] < kc_up[i] and bb_low[i] > kc_low[i]
            squeeze_run = squeeze_run + 1 if squeezed else 0
            if squeeze_run >= squeeze_bars:
                latch = True
        if i > 0 and bb_mid[i] and bb_mid[i - 1]:
            if bars[i - 1]["close"] >= bb_mid[i - 1] and b["close"] < bb_mid[i]:
                latch = False

        # --- entry ---
        if pos is None and latch and i > 0 and i > cooldown_until:
            crossed = (bb_up[i] and bb_up[i - 1]
                       and bars[i - 1]["close"] <= bb_up[i - 1]
                       and b["close"] > bb_up[i])
            trend_ok = (adx[i] is not None and adx[i] > adx_min
                        and pdi[i] is not None and mdi[i] is not None
                        and pdi[i] > mdi[i])
            daily_ok = day_pnl > -0.02 * day_start_balance
            if crossed and trend_ok and daily_ok and atr[i]:
                notional = balance * size_pct / 100
                f = notional * fee
                fees += f
                qty = (notional - f) / b["close"]
                balance -= notional
                risk = stop_atr * atr[i]
                pos = {
                    "entry_i": i, "entry": b["close"], "qty": qty,
                    "cost": notional, "risk": risk,
                    "stop": b["close"] - risk,
                    "target": b["close"] + target_r * risk,
                    "entry_time": datetime.fromtimestamp(
                        b["ts"] / 1000, tz=timezone.utc).isoformat(),
                }
                latch = False
                squeeze_run = 0

        equity = balance + (pos["qty"] * b["close"] if pos else 0.0)
        peak = max(peak, equity)
        max_dd = max(max_dd, peak - equity)

    wins = [t for t in trades if t["pnl_usdt"] > 0]
    gross_win = sum(t["pnl_usdt"] for t in wins)
    gross_loss = -sum(t["pnl_usdt"] for t in trades if t["pnl_usdt"] <= 0)
    return {
        "bars": len(bars),
        "period_utc": [
            datetime.fromtimestamp(bars[0]["ts"] / 1000, tz=timezone.utc).isoformat(),
            datetime.fromtimestamp(bars[-1]["ts"] / 1000, tz=timezone.utc).isoformat(),
        ],
        "start_balance_usdt": start_balance,
        "end_balance_usdt": round(balance, 2),
        "open_position_at_end": pos is not None,
        "closed_positions": len(trades),
        "wins": len(wins),
        "win_rate_pct": round(100 * len(wins) / len(trades), 1) if trades else None,
        "fees_usdt": round(fees, 2),
        "max_drawdown_usdt": round(max_dd, 2),
        "profit_factor": round(gross_win / gross_loss, 3) if gross_loss else None,
        "trades": trades,
    }


if __name__ == "__main__":
    bars = load_bars(sys.argv[1] if len(sys.argv) > 1 else ".")
    result = run(bars)
    neighbours = {}
    for label, kw in [
        ("squeeze_bars=4", {"squeeze_bars": 4}),
        ("squeeze_bars=10", {"squeeze_bars": 10}),
        ("adx_min=15", {"adx_min": 15.0}),
        ("adx_min=25", {"adx_min": 25.0}),
        ("stop_atr=1.5", {"stop_atr": 1.5}),
        ("stop_atr=2.5", {"stop_atr": 2.5}),
        ("target_r=1.5", {"target_r": 1.5}),
        ("target_r=3", {"target_r": 3.0}),
    ]:
        r = run(bars, **kw)
        neighbours[label] = {
            "end_balance_usdt": r["end_balance_usdt"],
            "closed_positions": r["closed_positions"],
            "max_drawdown_usdt": r["max_drawdown_usdt"],
        }
    print(json.dumps({"independent_check_not_engine": result,
                      "parameter_neighbours": neighbours}, indent=2))
