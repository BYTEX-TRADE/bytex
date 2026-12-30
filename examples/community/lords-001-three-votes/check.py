"""Recalculates the strategy without the engine, and tests its timing. Reads the CSV files that get_data.py writes.

usage: python check.py <data-dir>
"""
import csv
import datetime as dt
import sys
from pathlib import Path

FEE, SHARE = 0.001, 0.95


def closes(name):
    with open(Path(sys.argv[1]) / f"{name}.csv", newline="") as file:
        return [float(row["close"]) for row in csv.DictReader(file)]


def mean(values, day, count):
    return sum(values[day - count + 1:day + 1]) / count


bitcoin, dollar, american = closes("btcusdt"), closes("usdcusdt"), closes("btcusd")
first = dt.date(2023, 3, 13)
days = [first + dt.timedelta(n) for n in range(len(bitcoin))]
gap = [abs(price - 1) for price in dollar]
premium = [a * d / b - 1 for a, d, b in zip(american, dollar, bitcoin)]
move = [0.0] + [now / before - 1 for before, now in zip(bitcoin, bitcoin[1:])]


def hold(day):
    """1 when at least two votes say to hold bitcoin after the close of this day."""
    month = move[day - 29:day + 1]
    return int((mean(gap, day, 7) <= mean(gap, day, 90))
               + (mean(premium, day, 7) > mean(premium, day, 90))
               + (sum(m * m for m in month if m > 0) > sum(m * m for m in month if m < 0)) >= 2)


def result(positions, fee=FEE, share=SHARE):
    """Return and largest drop, in percent, of (day, position) pairs, each held over the following day."""
    money = peak = 1.0
    drop = held = 0
    for day, position in positions:
        money *= 1 + share * (position * move[day + 1] - abs(position - held) * fee)
        held, peak = position, max(peak, money)
        drop = max(drop, 1 - money / peak)
    return f"{100 * (money - 1):7.1f}%   largest drop {100 * drop:4.1f}%", money


for name, start, end in (("design", dt.date(2023, 6, 10), dt.date(2025, 3, 31)), ("test", dt.date(2025, 3, 31), dt.date(2026, 11, 30))):
    span = [n for n, day in enumerate(days) if start <= day < end]
    votes = [hold(n) for n in span]
    shifted = sorted(result(zip(span, votes[k:] + votes[:k]))[1] for k in range(5, len(votes) - 5))
    text, money = result(zip(span, votes))
    print(f"{name}: {start} to {end}, bitcoin held {100 * sum(votes) / len(votes):.0f}% of days")
    print("  strategy             ", text)
    print("  holding bitcoin      ", result([(n, 1) for n in span])[0])
    print("  every trade a day late", result([(n, hold(n - 1)) for n in span if n > 89])[0])
    print("  three times the fee  ", result(zip(span, votes), fee=3 * FEE)[0])
    print(f"  same trades, shifted in time: median {100 * (shifted[len(shifted) // 2] - 1):.1f}%, "
          f"strategy beats {100 * sum(m < money for m in shifted) / len(shifted):.0f}% of {len(shifted)} shifts")
