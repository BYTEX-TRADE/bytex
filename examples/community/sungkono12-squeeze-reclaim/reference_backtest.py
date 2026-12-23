#!/usr/bin/env python3
"""Independent reference check for the Squeeze MFI release strategy.

Fetches public BTC-USDT 4h candles from OKX's public history API (no key),
re-implements the strategy gates in plain Python, and prints summary stats.
This is a cross-check, not the Bytex engine result: fills are next-bar-open,
fees are 0.1% per side, and intrabar stop/target order is conservative
(stop checked before target on the same bar).

Usage: python3 reference_backtest.py
"""
import json
import math
import statistics
import urllib.request
from datetime import datetime, timezone

START = int(datetime(2025, 1, 1, tzinfo=timezone.utc).timestamp() * 1000)
END = int(datetime(2026, 12, 1, tzinfo=timezone.utc).timestamp() * 1000)
FEE = 0.001
WIDTH_MAX, MFI_MIN, ADX_MIN = 0.05, 55.0, 20.0


def fetch():
    bars, after = [], ""
    while True:
        url = ("https://www.okx.com/api/v5/market/history-candles"
               "?instId=BTC-USDT&bar=4H&limit=100" + (f"&after={after}" if after else ""))
        req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
        with urllib.request.urlopen(req, timeout=30) as r:
            rows = json.load(r)["data"]
        if not rows:
            break
        bars += rows
        after = rows[-1][0]
        if int(after) < START:
            break
    rows = sorted((b for b in bars if START <= int(b[0]) < END), key=lambda b: int(b[0]))
    return [(int(x[0]), float(x[1]), float(x[2]), float(x[3]), float(x[4]), float(x[5])) for x in rows]


def atr_series(bars, period=14):
    out, prev_close, acc = [None] * len(bars), None, None
    for i, (_, _, h, l, c, _) in enumerate(bars):
        tr = h - l if prev_close is None else max(h - l, abs(h - prev_close), abs(l - prev_close))
        acc = tr if acc is None else (acc * (period - 1) + tr) / period
        if i >= period:
            out[i] = acc
        prev_close = c
    return out


def mfi_series(bars, period=14):
    out = [None] * len(bars)
    flows = []
    for i, (_, _, h, l, c, v) in enumerate(bars):
        tp = (h + l + c) / 3
        if i == 0:
            flows.append((0.0, 0.0))
        else:
            prev_tp = sum(bars[i - 1][2:5]) / 3
            flows.append((tp * v, 0.0) if tp > prev_tp else (0.0, tp * v) if tp < prev_tp else (0.0, 0.0))
    for i in range(period, len(bars)):
        pos = sum(f[0] for f in flows[i - period + 1:i + 1])
        neg = sum(f[1] for f in flows[i - period + 1:i + 1])
        out[i] = 100.0 if neg == 0 else 100 - 100 / (1 + pos / neg)
    return out


def adx_series(bars, period=14):
    # Wilder ADX, seeded with simple sums over the first period.
    n = len(bars)
    trs, pdms, mdms = [0.0] * n, [0.0] * n, [0.0] * n
    for i in range(1, n):
        _, _, h, l, c, _ = bars[i]
        ph, pl, pc = bars[i - 1][2], bars[i - 1][3], bars[i - 1][4]
        trs[i] = max(h - l, abs(h - pc), abs(l - pc))
        up, down = h - ph, pl - l
        pdms[i] = up if up > down and up > 0 else 0.0
        mdms[i] = down if down > up and down > 0 else 0.0
    out = [None] * n
    if n <= 2 * period:
        return out
    str_ = sum(trs[1:period + 1]); sp = sum(pdms[1:period + 1]); sm = sum(mdms[1:period + 1])
    dxs = []
    for i in range(period + 1, n):
        str_ = str_ - str_ / period + trs[i]
        sp = sp - sp / period + pdms[i]
        sm = sm - sm / period + mdms[i]
        pdi = 100 * sp / str_ if str_ else 0.0
        mdi = 100 * sm / str_ if str_ else 0.0
        dx = 100 * abs(pdi - mdi) / (pdi + mdi) if (pdi + mdi) else 0.0
        dxs.append(dx)
        if len(dxs) >= period:
            out[i] = sum(dxs[-period:]) / period if len(dxs) == period else (out[i - 1] * (period - 1) + dx) / period
    return out


def main():
    bars = fetch()
    closes = [b[4] for b in bars]
    atr, mfi, adx = atr_series(bars), mfi_series(bars), adx_series(bars)
    balance, peak, max_dd = 100_000.0, 100_000.0, 0.0
    trades, wins, gross_win, gross_loss = 0, 0, 0.0, 0.0
    ema50, emas = closes[0], []
    for c in closes:
        ema50 = 2 / 51 * c + 49 / 51 * ema50
        emas.append(ema50)
    i = 60
    while i < len(bars) - 1:
        window = closes[i - 19:i + 1]
        mid, sd = statistics.mean(window), statistics.pstdev(window)
        squeezed = all(
            (4 * statistics.pstdev(closes[j - 19:j + 1]) / statistics.mean(closes[j - 19:j + 1])) < WIDTH_MAX
            for j in (i - 2, i - 1, i))
        reclaim = closes[i - 1] < mid and closes[i] > mid and closes[i] > emas[i]
        if not (squeezed and reclaim and mfi[i] and mfi[i] > MFI_MIN
                and adx[i] and adx[i] > ADX_MIN and closes[i] > closes[i - 10] and atr[i]):
            i += 1
            continue
        entry = bars[i + 1][1]
        stop_dist = 1.5 * atr[i]
        qty = min(balance * 0.01 / stop_dist, balance * 0.25 / entry)
        stop, target, exit_price, held = entry - stop_dist, entry + 2 * stop_dist, None, 0
        j = i + 1
        while j < len(bars) and held < 42:
            _, _, h, l, c, _ = bars[j]
            if l <= stop:
                exit_price = stop
                break
            if h >= target:
                exit_price = target
                break
            if h >= entry + stop_dist:
                stop = max(stop, entry)  # breakeven after 1R
            held += 1
            j += 1
        if exit_price is None:
            j = min(j, len(bars) - 1)
            exit_price = bars[j][4]
        pnl = qty * (exit_price - entry) - FEE * qty * (entry + exit_price)
        balance += pnl
        peak = max(peak, balance)
        max_dd = max(max_dd, peak - balance)
        trades += 1
        if pnl > 0:
            wins += 1; gross_win += pnl
        else:
            gross_loss -= pnl
        i = j + 1
    pf = gross_win / gross_loss if gross_loss else math.inf
    print(f"bars={len(bars)} trades={trades} wins={wins} final={balance:.2f} USDT "
          f"max_drawdown={max_dd:.2f} USDT profit_factor={pf:.3f}")


if __name__ == "__main__":
    main()
