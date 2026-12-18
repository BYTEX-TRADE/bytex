#!/usr/bin/env python3
"""Mirror backtest for riansherin-squeeze-volume-breakout.

This is NOT the Bytex engine. It re-implements the same rules as strategy.json
in plain Python over real public Binance spot BTCUSDT 4h klines, so the entry
has honest, checkable figures before the engine run (which needs dotnet).

Indicator definitions follow the engine source (Bytex.Indicators /
Bytex.Documents) so the mirror tracks the document as closely as a bar-level
re-implementation can:
  - Bollinger Bands(20, 2) over typical price (H+L+C)/3, population stdev,
    width = (upper - lower) / middle.
  - Z-score over a rolling window including the current value, population
    stdev, published only once the window is full.
  - EMA seeded with the first close, alpha = 2 / (period + 1).
  - ATR(14) Wilder smoothing, seeded as a running mean for the first period.

Rules (long only, evaluated on the 4h bar close):
  1. Compression: z-score(100) of Bollinger width < -0.5, held 6 bars.
  2. Breakout: close crosses above the Bollinger upper band this bar.
  3. Volume confirmation: z-score(20) of bar volume > 1.0.
  4. Trend filter: close > EMA(100).
  Entry fills at the NEXT bar open (conservative; the engine may fill at the
  signal bar close, so engine figures will differ somewhat).
  Sizing: risk 1% of equity to a stop 2 x ATR(14, signal bar) below entry,
  notional capped at 25% of equity. One position at a time.
  Exits: stop at entry - 2 ATR; target at entry + 6 ATR (3R); once a bar's
  high reaches entry + 3 ATR (1.5R) the stop trails 2 ATR behind each bar
  close (never loosens, effective next bar); time stop after 42 bars held
  (exit at that bar's close). Intrabar, the stop is checked before the
  target (pessimistic); a gap through the stop fills at the bar open.
  Fees: 0.1% of notional on entry and on exit. No slippage beyond the
  next-open fill assumption.

Usage:
  python3 mirror_backtest.py                 # fetch data, run, write mirror-result.json
  python3 mirror_backtest.py --write-csv btcusdt-4h.csv
"""
import argparse
import csv
import hashlib
import json
import math
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

SYMBOL = "BTCUSDT"
INTERVAL = "4h"
START_MS = int(datetime(2023, 1, 1, tzinfo=timezone.utc).timestamp() * 1000)
API = "https://data-api.binance.vision/api/v3/klines"

# Strategy parameters -- keep in sync with strategy.json defaults.
BB_PERIOD, BB_K = 20, 2.0
WIDTH_Z_PERIOD, SQUEEZE_Z_MAX, SQUEEZE_HOLD_BARS = 100, -0.5, 6
VOL_Z_PERIOD, VOL_Z_MIN = 20, 1.0
EMA_PERIOD = 100
ATR_PERIOD, STOP_ATR, TARGET_R = 14, 2.0, 3.0
TRAIL_AFTER_R, TRAIL_ATR = 1.5, 2.0
TIME_STOP_BARS = 42
RISK_PCT, MAX_NOTIONAL_PCT = 1.0, 25.0
START_EQUITY = 10_000.0
FEE_RATE = 0.001  # 0.1% per side


def fetch_klines():
    """Public klines, no key. api.binance.com is geo-restricted from some
    regions; data-api.binance.vision serves the same public market data."""
    bars, start = [], START_MS
    now_ms = int(datetime.now(timezone.utc).timestamp() * 1000)
    while True:
        url = f"{API}?symbol={SYMBOL}&interval={INTERVAL}&startTime={start}&limit=1000"
        out = subprocess.run(["curl", "-s", url], capture_output=True, text=True, check=True)
        rows = json.loads(out.stdout)
        if not rows:
            break
        for r in rows:
            if r[6] < now_ms:  # only closed bars
                bars.append({
                    "open_time": r[0], "open": float(r[1]), "high": float(r[2]),
                    "low": float(r[3]), "close": float(r[4]), "volume": float(r[5]),
                    "close_time": r[6],
                })
        if len(rows) < 1000:
            break
        start = rows[-1][0] + 1
    bars.sort(key=lambda b: b["open_time"])
    # De-duplicate defensively, keep first.
    seen, uniq = set(), []
    for b in bars:
        if b["open_time"] not in seen:
            seen.add(b["open_time"])
            uniq.append(b)
    return uniq


def pstdev(xs):
    m = sum(xs) / len(xs)
    return m, math.sqrt(sum((x - m) ** 2 for x in xs) / len(xs))


def indicators(bars):
    n = len(bars)
    typical = [(b["high"] + b["low"] + b["close"]) / 3 for b in bars]
    upper = [None] * n
    width = [None] * n
    for i in range(BB_PERIOD - 1, n):
        m, sd = pstdev(typical[i - BB_PERIOD + 1:i + 1])
        upper[i] = m + BB_K * sd
        width[i] = (2 * BB_K * sd) / m if m else 0.0

    def zscore(series, period):
        out = [None] * n
        for i in range(n):
            if series[i] is None:
                continue
            window = series[i - period + 1:i + 1]
            if len(window) < period or any(v is None for v in window):
                continue
            m, sd = pstdev(window)
            out[i] = 0.0 if sd == 0 else (series[i] - m) / sd
        return out

    width_z = zscore(width, WIDTH_Z_PERIOD)
    vol_z = zscore([b["volume"] for b in bars], VOL_Z_PERIOD)

    ema = [None] * n
    alpha = 2 / (EMA_PERIOD + 1)
    val = None
    for i, b in enumerate(bars):
        val = b["close"] if val is None else alpha * b["close"] + (1 - alpha) * val
        if i + 1 >= EMA_PERIOD:
            ema[i] = val

    atr = [None] * n
    val, prev_close = 0.0, None
    for i, b in enumerate(bars):
        tr = b["high"] - b["low"]
        if prev_close is not None:
            tr = max(tr, abs(b["high"] - prev_close), abs(b["low"] - prev_close))
        prev_close = b["close"]
        count = i + 1
        if count <= ATR_PERIOD:
            val += (tr - val) / count
        else:
            val = (val * (ATR_PERIOD - 1) + tr) / ATR_PERIOD
        if count >= ATR_PERIOD:
            atr[i] = val
    return upper, width_z, vol_z, ema, atr


def run(bars):
    upper, width_z, vol_z, ema, atr = indicators(bars)
    cash = START_EQUITY
    pos = None          # dict(entry, qty, stop, target, atr0, entry_i, trailing)
    pending = None      # signal dict to fill at next open
    trades, equity_curve = [], []
    squeeze_streak = 0

    def close_position(i, price, reason):
        nonlocal cash, pos
        proceeds = pos["qty"] * price
        fee = proceeds * FEE_RATE
        cash += proceeds - fee
        pnl = (price - pos["entry"]) * pos["qty"] - pos["entry_fee"] - fee
        trades.append({
            "entry_time": iso(bars[pos["entry_i"]]["open_time"]),
            "exit_time": iso(bars[i]["open_time"]),
            "entry": round(pos["entry"], 2), "exit": round(price, 2),
            "qty_btc": round(pos["qty"], 6), "reason": reason,
            "bars_held": i - pos["entry_i"], "pnl_usdt": round(pnl, 2),
            "fees_usdt": round(pos["entry_fee"] + fee, 2),
        })
        pos = None

    for i, b in enumerate(bars):
        # Fill a pending signal at this bar's open.
        if pending is not None and pos is None:
            entry = b["open"]
            equity = cash
            risk_dist = STOP_ATR * pending["atr"]
            qty = min(RISK_PCT / 100 * equity / risk_dist,
                      MAX_NOTIONAL_PCT / 100 * equity / entry)
            fee = qty * entry * FEE_RATE
            cash -= qty * entry + fee
            pos = {"entry": entry, "qty": qty, "entry_fee": fee,
                   "stop": entry - risk_dist,
                   "target": entry + TARGET_R * risk_dist,
                   "atr0": pending["atr"], "entry_i": i, "trailing": False}
            pending = None

        # Manage an open position intrabar (stop before target: pessimistic).
        if pos is not None:
            if b["open"] <= pos["stop"]:
                close_position(i, b["open"], "stop-gap")
            elif b["low"] <= pos["stop"]:
                close_position(i, pos["stop"], "stop")
            elif b["high"] >= pos["target"]:
                close_position(i, pos["target"], "target")
            elif i - pos["entry_i"] >= TIME_STOP_BARS:
                close_position(i, b["close"], "time-stop")
            else:
                if b["high"] >= pos["entry"] + TRAIL_AFTER_R * STOP_ATR * pos["atr0"]:
                    pos["trailing"] = True
                if pos["trailing"] and atr[i] is not None:
                    pos["stop"] = max(pos["stop"], b["close"] - TRAIL_ATR * atr[i])

        equity_curve.append(cash + (pos["qty"] * b["close"] if pos else 0.0))

        # Signal evaluation on the bar close.
        if width_z[i] is not None and width_z[i] < SQUEEZE_Z_MAX:
            squeeze_streak += 1
        else:
            squeeze_streak = 0
        crossed = (upper[i] is not None and upper[i - 1] is not None and i > 0
                   and bars[i - 1]["close"] <= upper[i - 1] and b["close"] > upper[i])
        if (pos is None and pending is None and crossed
                and squeeze_streak >= SQUEEZE_HOLD_BARS
                and vol_z[i] is not None and vol_z[i] > VOL_Z_MIN
                and ema[i] is not None and b["close"] > ema[i]
                and atr[i] is not None and i + 1 < len(bars)):
            pending = {"atr": atr[i]}

    if pos is not None:  # mark the tail honestly as a forced close
        close_position(len(bars) - 1, bars[-1]["close"], "end-of-data")
        equity_curve[-1] = cash

    peak, max_dd, max_dd_pct = -1e18, 0.0, 0.0
    for e in equity_curve:
        peak = max(peak, e)
        max_dd = max(max_dd, peak - e)
        if peak > 0:
            max_dd_pct = max(max_dd_pct, (peak - e) / peak * 100)

    wins = [t for t in trades if t["pnl_usdt"] > 0]
    gross_win = sum(t["pnl_usdt"] for t in wins)
    gross_loss = -sum(t["pnl_usdt"] for t in trades if t["pnl_usdt"] <= 0)
    return {
        "engine": "python-mirror (NOT the Bytex engine result)",
        "symbol": SYMBOL, "interval": INTERVAL,
        "data_source": f"{API}?symbol={SYMBOL}&interval={INTERVAL} (public, no key)",
        "bars": len(bars),
        "period_utc": [iso(bars[0]["open_time"]), iso(bars[-1]["open_time"])],
        "starting_equity_usdt": START_EQUITY,
        "final_equity_usdt": round(cash, 2),
        "net_pnl_usdt": round(cash - START_EQUITY, 2),
        "net_pnl_pct": round((cash / START_EQUITY - 1) * 100, 2),
        "buy_and_hold_pct": round((bars[-1]["close"] / bars[0]["close"] - 1) * 100, 2),
        "trades": len(trades),
        "winrate_pct": round(len(wins) / len(trades) * 100, 1) if trades else None,
        "profit_factor": round(gross_win / gross_loss, 3) if gross_loss else None,
        "max_drawdown_usdt": round(max_dd, 2),
        "max_drawdown_pct": round(max_dd_pct, 2),
        "total_fees_usdt": round(sum(t["fees_usdt"] for t in trades), 2),
        "fee_rate_per_side": FEE_RATE,
        "exit_reasons": {r: sum(1 for t in trades if t["reason"] == r)
                         for r in sorted({t["reason"] for t in trades})},
        "parameters": {
            "bbPeriod": BB_PERIOD, "bbK": BB_K, "widthZPeriod": WIDTH_Z_PERIOD,
            "squeezeZMax": SQUEEZE_Z_MAX, "squeezeHoldBars": SQUEEZE_HOLD_BARS,
            "volZPeriod": VOL_Z_PERIOD, "volZMin": VOL_Z_MIN, "emaPeriod": EMA_PERIOD,
            "atrPeriod": ATR_PERIOD, "stopAtr": STOP_ATR, "targetR": TARGET_R,
            "trailAfterR": TRAIL_AFTER_R, "trailAtr": TRAIL_ATR,
            "timeStopBars": TIME_STOP_BARS, "riskPct": RISK_PCT,
            "maxNotionalPct": MAX_NOTIONAL_PCT,
        },
        "assumptions": [
            "Signal on 4h bar close, entry fills at next bar open.",
            "Stop checked before target intrabar (pessimistic); gap through stop fills at open.",
            "Trailing stop updates at bar close, effective next bar.",
            "Fees 0.1% of notional per side; no extra slippage.",
            "Equity curve marked at each bar close for drawdown.",
        ],
        "trade_list": trades,
    }


def iso(ms):
    return datetime.fromtimestamp(ms / 1000, tz=timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--write-csv", help="also write the fetched bars as catalog CSV")
    ap.add_argument("--out", default=str(Path(__file__).with_name("mirror-result.json")))
    args = ap.parse_args()
    bars = fetch_klines()
    if len(bars) < 500:
        sys.exit(f"only {len(bars)} bars fetched, refusing to report")
    result = run(bars)
    csv_bytes = "".join(
        f"{b['open_time']},{b['open']},{b['high']},{b['low']},{b['close']},{b['volume']}\n"
        for b in bars).encode()
    result["catalog_csv_sha256"] = hashlib.sha256(
        b"timestamp,open,high,low,close,volume\n" + csv_bytes).hexdigest()
    if args.write_csv:
        with open(args.write_csv, "w", newline="") as f:
            f.write("timestamp,open,high,low,close,volume\n")
            f.write(csv_bytes.decode())
    Path(args.out).write_text(json.dumps(result, indent=2) + "\n")
    keys = ["bars", "period_utc", "final_equity_usdt", "net_pnl_usdt", "net_pnl_pct",
            "buy_and_hold_pct", "trades", "winrate_pct", "profit_factor",
            "max_drawdown_usdt", "max_drawdown_pct", "total_fees_usdt", "exit_reasons"]
    print(json.dumps({k: result[k] for k in keys}, indent=2))


if __name__ == "__main__":
    main()
