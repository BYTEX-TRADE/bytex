#!/usr/bin/env python3
"""Deterministic synthetic 1m OHLCV bar generator for BYTEX community strategy verification."""
import argparse
import csv
import datetime as dt
import math
import random


def generate_bars(seed: int, bars: int, start_iso: str, base_price: float = 50000.0):
    rng = random.Random(seed)
    start_dt = dt.datetime.fromisoformat(start_iso.replace("Z", "+00:00"))
    price = base_price
    rows = []
    for i in range(bars):
        ts = (start_dt + dt.timedelta(minutes=i)).strftime("%Y-%m-%dT%H:%M:%SZ")
        wave = math.sin(i / 45.0) * 180.0 + math.sin(i / 11.0) * 85.0
        drift = math.cos(i / 180.0) * 35.0
        shock = rng.gauss(0.0, 95.0)
        open_p = round(max(1000.0, price), 2)
        close_p = round(max(1000.0, base_price + wave * 6.0 + drift * 8.0 + shock + (price - base_price) * 0.45), 2)
        wick_up = abs(rng.gauss(45.0, 35.0))
        wick_dn = abs(rng.gauss(45.0, 35.0))
        high_p = round(max(open_p, close_p) + wick_up, 2)
        low_p = round(max(100.0, min(open_p, close_p) - wick_dn), 2)
        vol = round(max(1.0, 25.0 + abs(close_p - open_p) * 0.15 + rng.uniform(0.0, 40.0)), 4)
        rows.append((ts, f"{open_p:.2f}", f"{high_p:.2f}", f"{low_p:.2f}", f"{close_p:.2f}", f"{vol:.4f}"))
        price = close_p
    return rows


def main():
    parser = argparse.ArgumentParser(description="Generate deterministic 1m OHLCV bars for BYTEX catalog import.")
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--bars", type=int, default=5000)
    parser.add_argument("--start", default="2025-01-01T00:01:00Z")
    parser.add_argument("--base-price", type=float, default=50000.0)
    parser.add_argument("--out", default="btc_1m.csv")
    args = parser.parse_args()

    rows = generate_bars(args.seed, args.bars, args.start, args.base_price)
    with open(args.out, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        w.writerows(rows)
    print(f"Generated {len(rows)} bars (seed={args.seed}, start={args.start}) -> {args.out}")


if __name__ == "__main__":
    main()
