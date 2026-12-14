import csv
import math
import os
import random
from datetime import datetime, timedelta, timezone

random.seed(42)
out_csv = os.path.join(os.path.dirname(__file__), "bars_sim_btcusdt.csv")
start = datetime(2026, 1, 1, 0, 0, tzinfo=timezone.utc)
price = 50000.0

with open(out_csv, "w", newline="", encoding="utf-8") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    for i in range(1500):
        # Gentle uptrend with periodic pullbacks so EMA21 > EMA55 + RSI dips trigger entries
        wave = math.sin(i / 28.0) * 420.0
        drift = 8.0 + (wave * 0.04) + random.uniform(-90.0, 95.0)
        o = round(price, 2)
        c = round(max(1000.0, o + drift), 2)
        h = round(max(o, c) + random.uniform(20.0, 140.0), 2)
        l = round(min(o, c) - random.uniform(20.0, 140.0), 2)
        vol = round(random.uniform(5.0, 45.0), 4)
        ts = (start + timedelta(minutes=i)).isoformat().replace("+00:00", "Z")
        w.writerow([ts, o, h, l, c, vol])
        price = c

print(f"Generated 1500 bars at {out_csv}")
