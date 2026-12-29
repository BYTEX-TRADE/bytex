#!/usr/bin/env python3
"""Python mirror of strategy.json (Efficiency-Gated Trend Pullback).

Why this exists: the submission's result.json must come from the Bytex
engine. This script reproduces the same rules in plain Python so the
figures can be checked without a .NET SDK, and so the author could run
the strategy honestly before submitting. It is NOT the engine: fill
modelling is simpler (next-open market fills, intrabar stop/target with
stop-first on ties, flat fee + slippage). The BYTEX team backtests every
community strategy itself; engine numbers may differ slightly.

Data: Binance Vision monthly spot klines, BTCUSDT 1h, 2025-07..2026-11.
Download (public, no key):
  for m in 2025-07 2025-08 2025-09 2025-10 2025-11 2025-12 2026-01 2026-02 2026-03 2026-04 2026-05 2026-06 2026-07 2026-08 2026-09 2026-10 2026-11; do
    curl -LO https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-$m.zip
  done
Then: python3 backtest.py <dir-with-zips> [result.json]
"""
import csv
import hashlib
import io
import json
import math
import sys
import zipfile
from datetime import datetime, timezone
from pathlib import Path

MONTHS = ["2025-07", "2025-08", "2025-09", "2025-10", "2025-11", "2025-12",
          "2026-01", "2026-02", "2026-03", "2026-04", "2026-05", "2026-06",
          "2026-07", "2026-08", "2026-09", "2026-10", "2026-11"]
START_BALANCE = 10_000.0  # USDT
FEE = 0.001               # 0.1% taker, each side
SLIPPAGE = 0.0005         # 0.05% adverse on every fill
RISK_PCT = 0.005
MAX_BALANCE_PCT = 0.25
EMA_N, ADX_N, RSI_N, ATR_N = 50, 14, 14, 14
ADX_MIN, RSI_DIP, RSI_TRIGGER, RSI_RESET = 22.0, 40.0, 45.0, 55.0
VOL_FLOOR, VOL_CAP = 0.002, 0.03
STOP_ATR, TARGET_R, TIME_STOP = 2.0, 1.5, 72
COOLDOWN_BARS = 24


def load_bars(data_dir: Path):
    bars, files = [], []
    for m in MONTHS:
        name = f"BTCUSDT-1h-{m}.zip"
        raw = (data_dir / name).read_bytes()
        files.append({"file": name, "sha256": hashlib.sha256(raw).hexdigest()})
        with zipfile.ZipFile(io.BytesIO(raw)) as z:
            text = z.read(z.namelist()[0]).decode()
        for row in csv.reader(io.StringIO(text)):
            if not row or not row[0].isdigit():
                continue  # header
            ts = int(row[0])
            if ts > 10**15:  # microseconds -> ms
                ts //= 1000
            bars.append({
                "ts": ts, "open": float(row[1]), "high": float(row[2]),
                "low": float(row[3]), "close": float(row[4]),
                "volume": float(row[5]),
            })
    bars.sort(key=lambda b: b["ts"])
    return bars, files


def ema_series(closes, n):
    out = [None] * len(closes)
    if len(closes) < n:
        return out
    k = 2 / (n + 1)
    val = sum(closes[:n]) / n
    out[n - 1] = val
    for i in range(n, len(closes)):
        val = closes[i] * k + val * (1 - k)
        out[i] = val
    return out


def wilder(values, n):
    """Wilder smoothing seeded with SMA of first n values; None before."""
    out = [None] * len(values)
    seed = [v for v in values[:n] if v is not None]
    if len(seed) < n:
        return out
    val = sum(seed) / n
    out[n - 1] = val
    for i in range(n, len(values)):
        if values[i] is None:
            out[i] = val
            continue
        val = (val * (n - 1) + values[i]) / n
        out[i] = val
    return out


def indicators(bars):
    closes = [b["close"] for b in bars]
    ema = ema_series(closes, EMA_N)
    gains, losses, trs = [0.0], [0.0], [bars[0]["high"] - bars[0]["low"]]
    plus_dm, minus_dm = [0.0], [0.0]
    for i in range(1, len(bars)):
        d = closes[i] - closes[i - 1]
        gains.append(max(d, 0.0))
        losses.append(max(-d, 0.0))
        trs.append(max(bars[i]["high"] - bars[i]["low"],
                       abs(bars[i]["high"] - closes[i - 1]),
                       abs(bars[i]["low"] - closes[i - 1])))
        up = bars[i]["high"] - bars[i - 1]["high"]
        down = bars[i - 1]["low"] - bars[i]["low"]
        plus_dm.append(up if up > down and up > 0 else 0.0)
        minus_dm.append(down if down > up and down > 0 else 0.0)
    avg_gain, avg_loss = wilder(gains, RSI_N), wilder(losses, RSI_N)
    rsi = [None] * len(bars)
    for i in range(len(bars)):
        if avg_gain[i] is not None:
            rsi[i] = 100.0 if avg_loss[i] == 0 else 100 - 100 / (1 + avg_gain[i] / avg_loss[i])
    atr = wilder(trs, ATR_N)
    tr_s, plus_s, minus_s = wilder(trs, ADX_N), wilder(plus_dm, ADX_N), wilder(minus_dm, ADX_N)
    dx = [None] * len(bars)
    for i in range(len(bars)):
        if tr_s[i]:
            pdi, mdi = 100 * plus_s[i] / tr_s[i], 100 * minus_s[i] / tr_s[i]
            dx[i] = 100 * abs(pdi - mdi) / (pdi + mdi) if (pdi + mdi) else 0.0
    adx = wilder([d if d is not None else 0.0 for d in dx], ADX_N)
    # ADX needs its own warmup after DX exists; blank the early values.
    first_dx = next((i for i, d in enumerate(dx) if d is not None), len(bars))
    for i in range(min(first_dx + ADX_N, len(bars))):
        adx[i] = None
    return ema, rsi, atr, adx


def run(bars):
    ema, rsi, atr, adx = indicators(bars)
    cash = START_BALANCE
    pos = None            # dict(qty, entry, stop, target, entry_bar, entry_fee)
    pending_entry = None  # (stop_distance_atr) decided at close, fills next open
    pending_exit = None   # reason decided at close, fills next open
    dip_latch = False
    cooldown_until = -1
    trades, fills = [], 0
    equity_curve = []
    fees_paid = 0.0

    def close_position(i, price, reason):
        nonlocal cash, pos, fills, fees_paid, cooldown_until
        fill = price * (1 - SLIPPAGE)
        proceeds = pos["qty"] * fill
        fee = proceeds * FEE
        fees_paid += fee
        cash += proceeds - fee
        pnl = (proceeds - fee) - (pos["qty"] * pos["entry"] + pos["entry_fee"])
        fills += 1
        trades.append({
            "entry_time": iso(bars[pos["entry_bar"]]["ts"]),
            "exit_time": iso(bars[i]["ts"]),
            "entry_price": round(pos["entry"], 2),
            "exit_price": round(fill, 2),
            "qty_btc": round(pos["qty"], 8),
            "pnl_usdt": round(pnl, 2),
            "exit_reason": reason,
            "bars_held": i - pos["entry_bar"],
        })
        if pnl < 0:
            cooldown_until = i + COOLDOWN_BARS
        pos = None

    for i, bar in enumerate(bars):
        # --- fills decided on the previous close happen at this open ---
        if pending_exit and pos:
            close_position(i, bar["open"], pending_exit)
            pending_exit = None
        if pending_entry is not None and not pos:
            entry = bar["open"] * (1 + SLIPPAGE)
            stop_dist = STOP_ATR * pending_entry
            qty = min(cash * RISK_PCT / stop_dist,
                      cash * MAX_BALANCE_PCT / entry)
            cost = qty * entry
            fee = cost * FEE
            if qty > 0 and cost + fee <= cash:
                cash -= cost + fee
                fees_paid += fee
                fills += 1
                pos = {"qty": qty, "entry": entry, "entry_fee": fee,
                       "stop": entry - stop_dist,
                       "target": entry + TARGET_R * stop_dist,
                       "entry_bar": i}
            pending_entry = None

        # --- intrabar stop / target (stop first if both touched) ---
        if pos and i > pos["entry_bar"]:
            if bar["low"] <= pos["stop"]:
                close_position(i, pos["stop"], "stop")
            elif bar["high"] >= pos["target"]:
                close_position(i, pos["target"], "target")

        equity = cash + (pos["qty"] * bar["close"] if pos else 0.0)
        equity_curve.append(equity)

        # --- decisions on this close ---
        if None in (ema[i], rsi[i], atr[i], adx[i]) or i < EMA_N + 5:
            continue
        if rsi[i] < RSI_DIP:
            dip_latch = True
        if rsi[i] > RSI_RESET:
            dip_latch = False

        if pos:
            below = sum(1 for j in (i - 1, i)
                        if ema[j] is not None and bars[j]["close"] < ema[j])
            if below == 2:
                pending_exit = "trend_break"
            elif i - pos["entry_bar"] >= TIME_STOP:
                pending_exit = "time_stop"
        elif pending_entry is None and i > cooldown_until:
            rsi_cross = rsi[i - 1] is not None and rsi[i - 1] <= RSI_TRIGGER < rsi[i]
            vol_ratio = atr[i] / bar["close"]
            if (bar["close"] > ema[i]
                    and ema[i] > ema[i - 5]
                    and adx[i] >= ADX_MIN
                    and dip_latch
                    and rsi_cross
                    and VOL_FLOOR <= vol_ratio <= VOL_CAP):
                pending_entry = atr[i]
                dip_latch = False

    if pos:  # mark out at the final close so the result is complete
        close_position(len(bars) - 1, bars[-1]["close"], "end_of_data")
        equity_curve[-1] = cash

    peak, max_dd, max_dd_pct = -math.inf, 0.0, 0.0
    for e in equity_curve:
        peak = max(peak, e)
        max_dd = max(max_dd, peak - e)
        max_dd_pct = max(max_dd_pct, (peak - e) / peak * 100 if peak else 0)
    wins = [t for t in trades if t["pnl_usdt"] > 0]
    buy_hold = START_BALANCE * bars[-1]["close"] / bars[0]["close"]
    return {
        "starting_balance_usdt": START_BALANCE,
        "final_value_usdt": round(cash, 2),
        "net_pnl_usdt": round(cash - START_BALANCE, 2),
        "net_return_pct": round((cash / START_BALANCE - 1) * 100, 3),
        "buy_and_hold_final_usdt": round(buy_hold, 2),
        "fills": fills,
        "closed_trades": len(trades),
        "winning_trades": len(wins),
        "win_rate_pct": round(len(wins) / len(trades) * 100, 1) if trades else None,
        "max_drawdown_usdt": round(max_dd, 2),
        "max_drawdown_pct": round(max_dd_pct, 3),
        "fees_paid_usdt": round(fees_paid, 2),
        "trades": trades,
    }


def iso(ts_ms):
    return datetime.fromtimestamp(ts_ms / 1000, tz=timezone.utc).isoformat()


def main():
    data_dir = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(".")
    bars, files = load_bars(data_dir)
    result = {
        "strategy": "the-cybergenius-efficiency-pullback",
        "source": "python-mirror (backtest.py) of strategy.json; NOT the Bytex "
                  "engine result. Engine run pending a .NET SDK; the BYTEX "
                  "team backtests community strategies itself.",
        "engine_commit_reviewed": "0cc833dadc17d5e616a2109f1c7f184541184ab8",
        "dataset": {
            "source": "Binance Vision public archive (data.binance.vision)",
            "market": "BTCUSDT spot, 1h klines",
            "months": MONTHS,
            "bars": len(bars),
            "from": iso(bars[0]["ts"]),
            "to": iso(bars[-1]["ts"]),
            "files": files,
        },
        "assumptions": {
            "fee_pct_per_side": FEE * 100,
            "slippage_pct_per_fill": SLIPPAGE * 100,
            "entry_fill": "next bar open after signal close",
            "intrabar_exit": "stop checked before target when both touched",
            "seed": None,
        },
        "summary": run(bars),
    }
    out = Path(sys.argv[2]) if len(sys.argv) > 2 else Path("result.json")
    out.write_text(json.dumps(result, indent=2) + "\n")
    s = result["summary"]
    print(f"bars={len(bars)} trades={s['closed_trades']} fills={s['fills']} "
          f"final={s['final_value_usdt']} USDT pnl={s['net_pnl_usdt']} "
          f"maxDD={s['max_drawdown_pct']}% win={s['win_rate_pct']}%")


if __name__ == "__main__":
    main()
