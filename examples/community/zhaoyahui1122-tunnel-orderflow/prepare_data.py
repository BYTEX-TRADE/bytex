#!/usr/bin/env python3
"""Aggregate Binance Vision aggTrades into footprint-preserving ticks + 15m bars.

Input : BTCUSDT-aggTrades-YYYY-MM-DD.zip files (Binance Vision daily archive).
Output: trades.csv  timestamp,price,size,side   (side: buy = taker buy, sell = taker sell)
        bars.csv    timestamp,open,high,low,close,volume

Aggregation: one output tick per (15m bar, price bucket, aggressor side), priced
at the bucket floor, sized with the summed quantity. Bar delta, CVD and the
footprint at bucket resolution are preserved exactly; intra-bar sequencing
and sub-bucket prices are not. isBuyerMaker=true means the buyer was the maker,
so the aggressor was the seller.
"""
import argparse, csv, glob, io, sys, zipfile
from collections import defaultdict

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--bucket", type=float, default=25.0)
    ap.add_argument("--out-trades", default="trades.csv")
    ap.add_argument("--out-bars", default="bars.csv")
    ap.add_argument("zips", nargs="+")
    a = ap.parse_args()

    ticks = defaultdict(float)          # (minute_ms, bucket, side) -> qty
    bars = {}                           # bar_ms -> [o,h,l,c,vol, first_ts, last_ts]
    raw = 0
    for path in sorted(a.zips):
        with zipfile.ZipFile(path) as z:
            name = z.namelist()[0]
            with z.open(name) as fh:
                for line in io.TextIOWrapper(fh, encoding="utf-8"):
                    p = line.rstrip("\n").split(",")
                    if len(p) < 7 or not p[0].isdigit():
                        continue  # header
                    price, qty = float(p[1]), float(p[2])
                    ts = int(p[5])
                    if ts > 10**15:      # microseconds in newer archives
                        ts //= 1000
                    side = "sell" if p[6].strip().lower() == "true" else "buy"
                    raw += 1
                    minute = ts - ts % 900000 + 840000  # stamped one minute before bar close
                    bucket = int(price // a.bucket) * a.bucket
                    ticks[(minute, bucket, side)] += qty
                    bar_ms = ts - ts % 900000
                    b = bars.get(bar_ms)
                    if b is None:
                        bars[bar_ms] = [price, price, price, price, qty, ts, ts]
                    else:
                        b[1] = max(b[1], price); b[2] = min(b[2], price); b[4] += qty
                        if ts < b[5]: b[0], b[5] = price, ts
                        if ts >= b[6]: b[3], b[6] = price, ts
        print(path, "raw so far", raw, file=sys.stderr)

    with open(a.out_trades, "w", newline="") as fh:
        w = csv.writer(fh); w.writerow(["timestamp", "price", "size", "side"])
        for (minute, bucket, side), qty in sorted(ticks.items()):
            w.writerow([minute, f"{bucket:.2f}", f"{qty:.6f}", side])
    with open(a.out_bars, "w", newline="") as fh:
        w = csv.writer(fh); w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for bar_ms in sorted(bars):
            o, h, l, c, v, _, _ = bars[bar_ms]
            # Bar timestamp is the close time, so the bar's own ticks (minute
            # starts inside the bar) are delivered before the bar closes.
            w.writerow([bar_ms + 900000, f"{o:.2f}", f"{h:.2f}", f"{l:.2f}", f"{c:.2f}", f"{v:.6f}"])
    print(f"raw={raw} aggregated_ticks={len(ticks)} bars={len(bars)}", file=sys.stderr)

if __name__ == "__main__":
    main()
