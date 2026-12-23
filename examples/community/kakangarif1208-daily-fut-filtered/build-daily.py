"""Build daily BTCUSDT bars (UTC days) from the paper-auto-trader 1h cache.

Source: ~/workspace/paper-auto-trader/backtest/data/BTCUSDT_1h.json
(4,320 1h bars, Binance via data-api.binance.vision, 2026-06-21..2026-12-18)
+ volumes.json (hourly base-volume, same timestamps).

Aggregation (no lookahead, no invention):
Grouping replicates the original paper backtest's `aggregate_daily`
(backtest.py): group by WIB calendar date of the 1h-bar CLOSE
(ts + 1h, Asia/Jakarta). Partial first/last days are KEPT, exactly as
the original did (its SMA-50 warmup covers the first partial day).
Daily timestamp = close of the WIB day (17:00 UTC on that date).
"""
import csv
import hashlib
import json
from datetime import datetime, timedelta, timezone

WIB = timezone(timedelta(hours=7))

SRC_DIR = "/home/hatch/workspace/paper-auto-trader/backtest/data"
OUT = "/home/hatch/workspace/bytex-community-build/btcusdt-daily.csv"

bars = json.load(open(f"{SRC_DIR}/BTCUSDT_1h.json"))["bars"]
vols = json.load(open(f"{SRC_DIR}/volumes.json"))["BTCUSDT"]

# sanity: hourly, contiguous, ts = open time
assert len(bars) == 4320, len(bars)
for a, b in zip(bars, bars[1:]):
    assert b["ts"] - a["ts"] == 3600_000, (a["ts"], b["ts"])
print("bars:", len(bars))
print("first bar open (UTC):", datetime.fromtimestamp(bars[0]["ts"] / 1000, timezone.utc))
print("last bar open (UTC):", datetime.fromtimestamp(bars[-1]["ts"] / 1000, timezone.utc))

# volume alignment: vols keyed by ts (ms, str); one extra entry 1h before bar 0
missing = [b["ts"] for b in bars if str(b["ts"]) not in vols]
assert not missing, f"missing volumes: {missing[:3]}"

days = {}
for b in bars:
    # close time = ts + 1h, WIB date (identical to backtest.py aggregate_daily)
    dt = datetime.fromtimestamp(b["ts"] / 1000, timezone.utc) + timedelta(hours=1)
    day = dt.astimezone(WIB).date().isoformat()
    v = vols[str(b["ts"])]
    d = days.setdefault(day, {"open": b["open"], "high": b["high"],
                              "low": b["low"], "close": b["close"], "volume": 0.0,
                              "n": 0})
    d["high"] = max(d["high"], b["high"])
    d["low"] = min(d["low"], b["low"])
    d["close"] = b["close"]
    d["volume"] += v
    d["n"] += 1

partial = {k: v["n"] for k, v in days.items() if v["n"] != 24}
print("days:", len(days), "partial days (bar count):", partial)

rows = []
for day in sorted(days):
    d = days[day]
    # timestamp = close of the WIB day = 17:00 UTC on that date
    rows.append({
        "timestamp": f"{day}T17:00:00Z",
        "open": d["open"], "high": d["high"], "low": d["low"],
        "close": d["close"], "volume": round(d["volume"], 5),
    })

with open(OUT, "w", newline="") as f:
    w = csv.DictWriter(f, fieldnames=["timestamp", "open", "high", "low", "close", "volume"])
    w.writeheader()
    w.writerows(rows)

sha = hashlib.sha256(open(OUT, "rb").read()).hexdigest()
print("rows written:", len(rows), "first:", rows[0], "last:", rows[-1])
print("csv sha256:", sha)

# ATR-14 (Wilder) as % of close, daily — to size the stop design honestly
closes = [r["close"] for r in rows]
highs = [r["high"] for r in rows]
lows = [r["low"] for r in rows]
trs = []
for i in range(1, len(rows)):
    trs.append(max(highs[i] - lows[i], abs(highs[i] - closes[i - 1]), abs(lows[i] - closes[i - 1])))
atr = sum(trs[:14]) / 14
atrs = [atr]
for tr in trs[14:]:
    atr = (atr * 13 + tr) / 14
    atrs.append(atr)
pct = [a / c * 100 for a, c in zip(atrs, closes[14:])]
pct15 = sorted(p * 1.5 for p in pct)
n = len(pct15)
print(f"ATR-14 daily: n={n} bars, 1.5xATR% min={pct15[0]:.2f} median={pct15[n//2]:.2f} max={pct15[-1]:.2f}")
print(f"bars where 1.5xATR% <= 1.5% (fixed-stop skip gate would allow): {sum(1 for p in pct15 if p <= 1.5)} / {n}")
print(f"bars where 1.5xATR% <= 3.0%: {sum(1 for p in pct15 if p <= 3.0)} / {n}")
print(f"bars where 1.5xATR% <= 5.0%: {sum(1 for p in pct15 if p <= 5.0)} / {n}")
# volume stats for the z-score proxy
import statistics
vol = [r["volume"] for r in rows]
print(f"daily volume: mean={statistics.mean(vol):.1f} median={statistics.median(vol):.1f} min={min(vol):.1f} max={max(vol):.1f}")
