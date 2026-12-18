#!/usr/bin/env python3
"""Independent Python reference check for the VWAP band reclaim strategy.

This is NOT the Bytex engine and its numbers are not an engine result.json.
It re-implements the document logic in plain Python over public Binance
BTCUSDT 1h klines (no API key) so a reviewer can sanity-check the idea
without a .NET SDK. Differences from the engine document: the breakeven
trail is not modelled, fills are at the bar close / stop / target price,
and the VWAP deviation band uses a rolling 50-bar stdev of (close - VWAP).

Usage: python3 reference_backtest.py
"""
import json
import statistics
import urllib.request
from datetime import datetime, timezone

START = int(datetime(2026, 6, 1, tzinfo=timezone.utc).timestamp() * 1000)
END = int(datetime(2026, 12, 1, tzinfo=timezone.utc).timestamp() * 1000)
FEE = 0.001  # 0.1% taker, each side


def fetch():
    bars, t = [], START
    while t < END:
        url = ("https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT"
               f"&interval=1h&startTime={t}&endTime={END}&limit=1000")
        req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
        chunk = json.loads(urllib.request.urlopen(req, timeout=30).read())
        if not chunk:
            break
        bars += chunk
        t = chunk[-1][0] + 3_600_000
    return bars


def main():
    bars = fetch()
    o = [float(b[1]) for b in bars]; h = [float(b[2]) for b in bars]
    lo = [float(b[3]) for b in bars]; c = [float(b[4]) for b in bars]
    v = [float(b[5]) for b in bars]; ts = [b[0] // 1000 for b in bars]
    print(f"bars={len(bars)} "
          f"{datetime.fromtimestamp(ts[0], timezone.utc)} .. "
          f"{datetime.fromtimestamp(ts[-1], timezone.utc)}")

    def atr(i, p=14):
        trs = [max(h[j] - lo[j], abs(h[j] - c[j - 1]), abs(lo[j] - c[j - 1]))
               for j in range(i - p + 1, i + 1)]
        return sum(trs) / p

    def mfi(i, p=14):
        pos = neg = 0.0
        for j in range(i - p + 1, i + 1):
            tp = (h[j] + lo[j] + c[j]) / 3
            tp0 = (h[j - 1] + lo[j - 1] + c[j - 1]) / 3
            if tp > tp0:
                pos += tp * v[j]
            elif tp < tp0:
                neg += tp * v[j]
        return 100.0 if neg == 0 else 100 - 100 / (1 + pos / neg)

    vwap, sess_low = [None] * len(bars), [None] * len(bars)
    cum_pv = cum_v = 0.0; day = None; sl = None
    for i in range(len(bars)):
        d = datetime.fromtimestamp(ts[i], timezone.utc).date()
        if d != day:
            day, cum_pv, cum_v, sl = d, 0.0, 0.0, lo[i]
        sl = min(sl, lo[i]); sess_low[i] = sl
        tp = (h[i] + lo[i] + c[i]) / 3
        cum_pv += tp * v[i]; cum_v += v[i]
        vwap[i] = cum_pv / cum_v if cum_v else c[i]

    lower = [None] * len(bars)
    for i in range(49, len(bars)):
        sd = statistics.pstdev([c[j] - vwap[j] for j in range(i - 49, i + 1)])
        lower[i] = vwap[i] - 1.5 * sd

    bal = peak = 100_000.0; max_dd = 0.0
    trades = []; pos = None; cooldown_until = -1
    for i in range(60, len(bars)):
        hour = datetime.fromtimestamp(ts[i], timezone.utc).hour
        if pos:
            exit_px = why = None
            if lo[i] <= pos["stop"]:
                exit_px, why = pos["stop"], "stop"
            elif h[i] >= pos["target"]:
                exit_px, why = pos["target"], "target"
            elif i - pos["i"] >= 48:
                exit_px, why = c[i], "time"
            if exit_px:
                pnl = pos["qty"] * (exit_px - pos["entry"]) \
                    - FEE * pos["qty"] * (pos["entry"] + exit_px)
                bal += pnl; trades.append((why, pnl))
                if pnl < 0:
                    cooldown_until = i + 12
                pos = None
            peak = max(peak, bal); max_dd = max(max_dd, peak - bal)
            continue
        if lower[i] is None or lower[i - 1] is None:
            continue
        cross = c[i - 1] <= lower[i - 1] and c[i] > lower[i]
        engulf = c[i] > o[i] and c[i - 1] < o[i - 1] \
            and c[i] >= o[i - 1] and o[i] <= c[i - 1]
        if cross and engulf and mfi(i) < 50 and 12 <= hour < 21 \
                and i > cooldown_until:
            entry = c[i]; stop = sess_low[i] - 0.5 * atr(i)
            if stop >= entry:
                continue
            risk = entry - stop
            qty = min(0.01 * bal / risk, 0.25 * bal / entry)
            pos = {"i": i, "entry": entry, "stop": stop,
                   "target": entry + 1.0 * risk, "qty": qty}

    wins = [p for _, p in trades if p > 0]
    losses = [p for _, p in trades if p <= 0]
    pf = sum(wins) / abs(sum(losses)) if losses and sum(losses) else None
    print(f"trades={len(trades)} wins={len(wins)} "
          f"exits={ {w: sum(1 for x, _ in trades if x == w) for w in ('stop', 'target', 'time')} }")
    print(f"final={bal:.2f} USDT pnl={bal - 100_000:.2f} "
          f"maxDrawdown={max_dd:.2f} profitFactor={pf:.3f}" if pf else
          f"final={bal:.2f} USDT pnl={bal - 100_000:.2f} maxDrawdown={max_dd:.2f}")


if __name__ == "__main__":
    main()
