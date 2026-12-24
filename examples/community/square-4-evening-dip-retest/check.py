#!/usr/bin/env python3
"""Checks this entry without any Engine code. Standard library only.

  python check.py <data-directory> <result.json>   the backtest window
  python check.py <data-directory> --history       the years the rule was chosen on (steps 2 and 3 only)

1. Replays the rule over the CSV files and compares every fill with result.json: time, side and price.
2. Clock placebo: the same rule started at each of the 24 hours, before costs.
3. Filters: the 21:00 trade with and without each condition, before costs.
4. Dates: this entry before and after July 2023, where the second article's data ends, before costs.
"""
import csv
import datetime
import json
import math
import pathlib
import statistics
import sys

HOUR, FIVE = 3_600_000, 300_000
JULY_2023 = 1_688_169_600_000
TREND, DIP, ATR_PERIOD, STOP_ATR = 480, 24, 24, 3


def read(path):
    with open(path, newline="") as f:
        return {int(r["timestamp"]): tuple(float(r[k]) for k in ("open", "high", "low", "close")) for r in csv.DictReader(f)}


def conditions(hourly):
    """{close time: (ATR, above its average, down on the day)} for every hour with enough history."""
    out, closes, atr, last = {}, [], 0.0, None
    for n, (t, (_, high, low, close)) in enumerate(sorted(hourly.items()), 1):
        true_range = high - low if last is None else max(high - low, abs(high - last), abs(low - last))
        atr += (true_range - atr) / min(n, ATR_PERIOD)
        last = close
        closes.append(close)
        if n >= TREND:
            out[t] = (atr, close > statistics.fmean(closes[-TREND:]), close < closes[-1 - DIP])
    return out


def trade(five, start, atr, fill):
    """Buys at start and sells two hours later, or at the stop. Returns [(time, side, price), ...]."""
    if start not in five:
        return None
    _, high, _, close = five[start]
    entry = close + (high - close) / 2 if fill else close
    stop = round(entry - STOP_ATR * atr, 2)
    for t in range(start + FIVE, start + 2 * HOUR + 1, FIVE):
        if t not in five:
            continue
        opened, _, low, close = five[t]
        if low <= stop:
            return [(start, "buy", entry), (t, "sell", min(opened, stop))]
    if start + 2 * HOUR not in five:
        return None
    return [(start, "buy", entry), (start + 2 * HOUR, "sell", close - (close - low) / 2 if fill else close)]


def summary(x):
    mean = statistics.fmean(x)
    return f"{len(x):6d}  {mean:7.1f}  {mean / (statistics.stdev(x) / math.sqrt(len(x))):5.2f}"


def filters(five, hours):
    """The 21:00 trade under each combination of the two conditions."""
    moves = []
    for start, (atr, up, down) in hours.items():
        done = trade(five, start, atr, fill=False) if start // HOUR % 24 == 21 else None
        if done:
            moves.append(((done[1][2] / done[0][2] - 1) * 10_000, up, down, start))
    print("\n21:00 trade           trades  mean bp     t   (before costs)")
    print("every evening       ", summary([m for m, _, _, _ in moves]))
    print("uptrend only        ", summary([m for m, up, _, _ in moves if up]))
    print("uptrend, down on day", summary([m for m, up, down, _ in moves if up and down]), "  <- this entry")
    print("uptrend, up on day  ", summary([m for m, up, down, _ in moves if up and not down]))
    if max(hours) > JULY_2023:
        print("entry, to 2023-06   ", summary([m for m, up, down, t in moves if up and down and t < JULY_2023]))
        print("entry, from 2023-07 ", summary([m for m, up, down, t in moves if up and down and t >= JULY_2023]))


def main():
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    data = pathlib.Path(sys.argv[1])
    history = sys.argv[2] == "--history"
    five, hourly = (read(data / f"BTCUSDT-{i}{'-history' if history else ''}.csv") for i in ("5m", "1h"))
    hours = conditions(hourly)
    signal = {t: atr for t, (atr, up, down) in hours.items() if up and down}
    by_hour = {h: [] for h in range(24)}
    for start, atr in signal.items():
        done = trade(five, start, atr, fill=False)
        if done:
            by_hour[start // HOUR % 24].append((done[1][2] / done[0][2] - 1) * 10_000)

    print("start  trades  mean bp     t   (before costs)")
    ranked = sorted(by_hour, key=lambda h: -statistics.fmean(by_hour[h]))
    for h in ranked:
        print(f"{h:02d}:00  {summary(by_hour[h])}{'   <- this entry' if h == 21 else ''}")
    print(f"21:00 ranks {ranked.index(21) + 1} of 24")
    filters(five, hours)
    if history:
        return

    expected = [leg for s, a in sorted(signal.items()) if s // HOUR % 24 == 21 for leg in trade(five, s, a, fill=True) or []]
    compare(expected, json.loads(pathlib.Path(sys.argv[2]).read_text(encoding="utf-8")))


def compare(expected, result):
    orders, actual = {}, []
    for fill in result["fills"]:  # an order can fill in pieces; compare it by its average price
        orders.setdefault(fill["clientOrderId"], []).append(fill)
    for pieces in orders.values():
        size = sum(float(p["lastQty"]) for p in pieces)
        price = sum(float(p["lastQty"]) * float(p["lastPx"]) for p in pieces) / size
        actual.append((pieces[0]["eventTime"] // 1_000_000, pieces[0]["side"], price))

    print(f"\nreplayed fills {len(expected)}, Engine orders filled {len(actual)}")
    different = [(e, a) for e, a in zip(expected, actual) if e[:2] != a[:2] or abs(e[2] - a[2]) > 0.02]
    for e, a in different[:10]:
        print("  differs:", datetime.datetime.fromtimestamp(e[0] / 1000, datetime.timezone.utc), "replay", e, "Engine", a)
    if different or len(expected) != len(actual):
        sys.exit(f"{len(different)} fills differ")
    print("every fill matches on time, side and price (within 0.02 USDT)")


if __name__ == "__main__":
    main()
