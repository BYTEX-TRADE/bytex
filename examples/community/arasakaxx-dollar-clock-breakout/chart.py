#!/usr/bin/env python3
"""Draws holdout-equity.svg: the two committed holdout runs and BTC bought and held, one point a day.

  python3 chart.py --prints data/dollar-clock/prints.csv

The strategy lines are the Engine's equity curves in result.json and hourly-control/result.json, read at 00:00 UTC. The BTC line
is 100,000 USDT put into BTC at the first print of the holdout, without fees. Standard library only.
"""
import argparse
import bisect
import sys
from datetime import datetime, timedelta, timezone
from pathlib import Path

sys.dont_write_bytecode = True  # no __pycache__ in this directory
from verify import DAY, HERE, PERIODS, equity_points, load, micros, read_prints

WIDTH, HEIGHT, LEFT, RIGHT, TOP, BOTTOM = 900, 430, 76, 180, 78, 48
INK, MUTED, GRID = "#191919", "#666666", "#e7e7e7"


def daily(points, start, end):
    """The last value at or before each 00:00 UTC, starting from 100,000."""
    times = [time for time, _ in points]
    return [100_000.0] + [points[bisect.bisect_right(times, day) - 1][1] for day in range(start + DAY, end + 1, DAY)]


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--prints", required=True, type=Path)
    parser.add_argument("--out", type=Path, default=HERE / "holdout-equity.svg")
    args = parser.parse_args()

    start, end = (micros(day) for day in PERIODS["holdout"])
    times, prices, _ = read_prints(args.prints)
    first, last = bisect.bisect_left(times, start), bisect.bisect_left(times, end)
    held = [(time, 100_000 * price / prices[first]) for time, price in zip(times[first:last], prices[first:last])]
    series = [
        ("BTC held, no fees", "#767676", daily(held, start, end)),
        ("Hourly bars", "#f47230", daily(equity_points(load(HERE / "hourly-control" / "result.json")), start, end)),
        ("Value bars", "#257de0", daily(equity_points(load(HERE / "result.json")), start, end)),
    ]
    values = [value for _, _, line in series for value in line]
    low, high = int(min(values) // 10_000) * 10_000, -int(-max(values) // 10_000) * 10_000
    days = len(series[0][2]) - 1
    x = lambda day: LEFT + (WIDTH - LEFT - RIGHT) * day / days
    y = lambda value: TOP + (HEIGHT - TOP - BOTTOM) * (high - value) / (high - low)
    text = lambda px, py, words, size=12, colour=MUTED, extra="": (
        f'<text x="{px:.1f}" y="{py:.1f}" font-size="{size}" fill="{colour}"{extra}>{words}</text>')

    out = [f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {WIDTH} {HEIGHT}" width="{WIDTH}" height="{HEIGHT}" '
           'font-family="Helvetica, Arial, sans-serif" role="img" aria-label="Holdout account value, one line per run and one for BTC held">',
           f'<rect width="{WIDTH}" height="{HEIGHT}" fill="#ffffff"/>',
           text(16, 26, "Holdout account value, June to November 2026", 16, INK, ' font-weight="bold"'),
           text(16, 46, "Start 100,000 USDT. After fees, except BTC held. One point a day at 00:00 UTC. The vertical axis does not start at 0."),
           text(16, 68, "Account value (USDT)")]
    for value in range(low, high + 1, 10_000):
        out.append(f'<line x1="{LEFT}" x2="{WIDTH - RIGHT}" y1="{y(value):.1f}" y2="{y(value):.1f}" stroke="{GRID}"/>')
        out.append(text(LEFT - 8, y(value) + 4, f"{value:,}", extra=' text-anchor="end"'))
    origin = datetime.fromtimestamp(start / 1e6, timezone.utc)
    for day in range(days + 1):
        date = origin + timedelta(days=day)
        if date.day == 1:
            out.append(f'<line x1="{x(day):.1f}" x2="{x(day):.1f}" y1="{HEIGHT - BOTTOM}" y2="{HEIGHT - BOTTOM + 5}" stroke="{MUTED}"/>')
            out.append(text(x(day), HEIGHT - BOTTOM + 19, f"1 {date:%b}", extra=' text-anchor="middle"'))
    out.append(text((LEFT + WIDTH - RIGHT) / 2, HEIGHT - 8, "Date (2026, UTC)", extra=' text-anchor="middle"'))
    for name, colour, line in series:
        points = " ".join(f"{x(day):.1f},{y(value):.1f}" for day, value in enumerate(line))
        out.append(f'<polyline points="{points}" fill="none" stroke="{colour}" stroke-width="2" stroke-linejoin="round"/>')
        out.append(f'<circle cx="{x(days):.1f}" cy="{y(line[-1]):.1f}" r="4" fill="{colour}"/>')
        out.append(text(x(days) + 10, y(line[-1]) + 4, f"{name} {line[-1]:,.0f}", 12, INK))
    args.out.write_text("\n".join(out + ["</svg>"]) + "\n", encoding="utf-8")
    print(f"wrote {args.out.name}: " + ", ".join(f"{name} {line[-1]:,.2f}" for name, _, line in series))


if __name__ == "__main__":
    main()
