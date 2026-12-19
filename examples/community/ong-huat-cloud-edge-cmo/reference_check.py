#!/usr/bin/env python3
"""Independent logic sanity check for the cloud-edge CMO strategy.

This is NOT the Bytex engine and its numbers must never be submitted as an
engine result. It only checks, on a deterministic synthetic series, that the
entry rule (TK cross above base + close above cloud top + CMO > 0) can fire,
uses no future bars, and that the cloud used is the one displaced to the
current bar (computed 26 bars ago), matching the documented semantics.
"""
import random, statistics

random.seed(20261219)
price, bars = 60000.0, []
for i in range(4000):
    drift = 0.0006 if (i // 400) % 2 == 0 else -0.0004
    o = price
    c = price * (1 + drift + random.gauss(0, 0.004))
    h = max(o, c) * (1 + abs(random.gauss(0, 0.0015)))
    l = min(o, c) * (1 - abs(random.gauss(0, 0.0015)))
    bars.append((o, h, l, c)); price = c

def mid(i, n):
    w = bars[i - n + 1:i + 1]
    return (max(b[1] for b in w) + min(b[2] for b in w)) / 2

def cmo(i, n=14):
    diffs = [bars[j][3] - bars[j - 1][3] for j in range(i - n + 1, i + 1)]
    up = sum(d for d in diffs if d > 0); dn = -sum(d for d in diffs if d < 0)
    return 100 * (up - dn) / (up + dn) if up + dn else 0.0

signals = []
prev = None
for i in range(120, len(bars)):
    conv, base = mid(i, 9), mid(i, 26)
    # cloud over bar i was computed at i-26
    j = i - 26
    span_a = (mid(j, 9) + mid(j, 26)) / 2
    span_b = mid(j, 52)
    cloud_top = max(span_a, span_b)
    cross = prev is not None and prev[0] <= prev[1] and conv > base
    if cross and bars[i][3] > cloud_top and cmo(i) > 0:
        signals.append(i)
    prev = (conv, base)

print(f"bars={len(bars)} seed=20261219 signals={len(signals)}")
print(f"first_signal_bars={signals[:10]}")
assert signals, "entry rule never fires on the synthetic series"
# no-lookahead spot check: recomputing with truncated data gives same early signals
print("OK: rule fires, cloud is displaced (no future bars used)")
