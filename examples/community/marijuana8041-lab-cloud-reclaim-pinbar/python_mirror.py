#!/usr/bin/env python3
"""Independent Python mirror of the cloud-reclaim-pinbar document rules.

Cross-check only: it re-implements the signal/exit logic in plain Python over
the same deterministic SYNTHETIC sample bars the Engine backtest used
(write-sample-catalog, 20000 bars). Fill model differs from the Engine
(signal-bar close entry, stop checked before target intrabar, 0.10% fee per
side), so figures will not match result.json exactly. Nothing here is real
market data or a real-money result.
Usage: python3 python_mirror.py [sample-bars.csv]
"""
import csv, json, sys
from datetime import datetime, timezone

path = sys.argv[1] if len(sys.argv) > 1 else "../../sample-bars.csv"
bars = []
with open(path) as fh:
    for r in csv.DictReader(fh):
        bars.append((int(r["ts_ns"]), float(r["open"]), float(r["high"]),
                     float(r["low"]), float(r["close"])))
n = len(bars)
H = [b[2] for b in bars]; L = [b[3] for b in bars]; C = [b[4] for b in bars]

def midpoint(period, i):
    if i + 1 < period: return None
    return (max(H[i-period+1:i+1]) + min(L[i-period+1:i+1])) / 2

# Ichimoku cloud as it applies to bar i (spans displaced 26 bars)
cloud_top = [None]*n; cloud_bot = [None]*n
for i in range(n):
    j = i - 26
    if j < 0: continue
    conv, base, span_b = midpoint(9, j), midpoint(26, j), midpoint(52, j)
    if None in (conv, base, span_b): continue
    span_a = (conv + base) / 2
    cloud_top[i] = max(span_a, span_b); cloud_bot[i] = min(span_a, span_b)

# Wilder ATR(14) and ADX(14)
atr = [None]*n; adx = [None]*n
tr = [H[0]-L[0]] + [max(H[i]-L[i], abs(H[i]-C[i-1]), abs(L[i]-C[i-1])) for i in range(1, n)]
a = sum(tr[1:15]) / 14; atr[14] = a
for i in range(15, n):
    a = (a*13 + tr[i]) / 14; atr[i] = a
pdm = [0.0]*n; mdm = [0.0]*n
for i in range(1, n):
    up, dn = H[i]-H[i-1], L[i-1]-L[i]
    pdm[i] = up if up > dn and up > 0 else 0.0
    mdm[i] = dn if dn > up and dn > 0 else 0.0
def wilder(x, period=14):
    out = [None]*n; s = sum(x[1:period+1]); out[period] = s
    for i in range(period+1, n):
        s = s - s/period + x[i]; out[i] = s
    return out
str_, sp, sm = wilder(tr), wilder(pdm), wilder(mdm)
dx = [None]*n
for i in range(n):
    if str_[i]:
        pdi, mdi = 100*sp[i]/str_[i], 100*sm[i]/str_[i]
        dx[i] = 100*abs(pdi-mdi)/(pdi+mdi) if (pdi+mdi) else 0.0
seed = [d for d in dx[14:28] if d is not None]
if len(seed) == 14:
    v = sum(seed)/14; adx[27] = v
    for i in range(28, n):
        v = (v*13 + dx[i])/14; adx[i] = v

def bullish_pinbar(i):
    o, h, l, c = bars[i][1], H[i], L[i], C[i]
    rng = h - l
    if rng <= 0: return False
    body = abs(c-o); lower_wick = min(o, c) - l
    return body <= 0.30*rng and lower_wick >= 0.66*rng

balance = 100_000.0; start = balance
pos = None; trades = []; cooldown_until = -1
day_key = None; day_pnl = 0.0; equity_peak = balance; max_dd = 0.0
for i in range(n):
    day = datetime.fromtimestamp(bars[i][0]/1e9, timezone.utc).date()
    if day != day_key: day_key, day_pnl = day, 0.0
    if pos:
        entry, stop, target, qty, opened, be = pos
        exit_px = None
        if L[i] <= stop: exit_px = stop
        elif H[i] >= target: exit_px = target
        elif i - opened >= 240: exit_px = C[i]
        if exit_px is None and not be and H[i] >= entry + (entry - stop):
            pos = (entry, entry, target, qty, opened, True)  # trail to breakeven after 1R
        if exit_px is not None:
            pnl = (exit_px - entry)*qty - 0.001*qty*(entry + exit_px)
            balance += pnl; day_pnl += pnl
            trades.append({"entry_bar": opened, "exit_bar": i, "entry": entry,
                           "exit": exit_px, "qty": qty, "pnl": round(pnl, 2)})
            if pnl < 0: cooldown_until = i + 60
            pos = None
    equity = balance + ((C[i]-pos[0])*pos[3] if pos else 0.0)
    equity_peak = max(equity_peak, equity); max_dd = max(max_dd, equity_peak-equity)
    if pos or i <= cooldown_until: continue
    if day_pnl <= -0.02*balance: continue
    if cloud_top[i] is None or atr[i] is None or adx[i] is None: continue
    if C[i] > cloud_top[i] and bullish_pinbar(i) and adx[i] > 18:
        entry = C[i]; stop = cloud_bot[i] - 0.5*atr[i]
        if stop >= entry: continue
        risk_amt = 0.005*balance
        qty = min(risk_amt/(entry-stop), 0.25*balance/entry)
        pos = (entry, stop, entry + 2*(entry-stop), qty, i, False)

wins = [t for t in trades if t["pnl"] > 0]
print(json.dumps({
    "data": "SYNTHETIC engine sample catalog, 20000 1-minute bars (not real market data)",
    "bars": n, "closed_trades": len(trades), "open_at_end": bool(pos),
    "win_rate_pct": round(100*len(wins)/len(trades), 1) if trades else 0,
    "net_pnl_usdt": round(balance-start, 2),
    "return_pct_on_100k": round(100*(balance-start)/start, 2),
    "max_drawdown_usdt_approx": round(max_dd, 2),
    "fees": "0.10% per side modelled",
}, indent=2))
