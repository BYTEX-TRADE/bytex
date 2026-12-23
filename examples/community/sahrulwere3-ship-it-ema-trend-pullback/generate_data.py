#!/usr/bin/env python3
"""Deterministic random-walk 1m bars for the backtest (seed 7, 5000 bars).
Same shape as the engine example generator: drift=(rand-0.48)*price*0.002."""
import random, datetime
random.seed(7)
price = 50000.0
ts = datetime.datetime(2025,1,1,tzinfo=datetime.timezone.utc)
print("timestamp,open,high,low,close,volume")
for _ in range(5000):
    drift = (random.random()-0.48)*price*0.002
    o = price; c = max(1.0, o+drift)
    h = max(o,c)+random.random()*price*0.001
    l = min(o,c)-random.random()*price*0.001
    v = 1+random.random()*10
    ts += datetime.timedelta(minutes=1)
    print(f"{ts.strftime('%Y-%m-%dT%H:%M:%SZ')},{o:.1f},{h:.1f},{l:.1f},{c:.1f},{v:.3f}")
    price = c
