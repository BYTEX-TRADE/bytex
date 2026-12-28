#!/usr/bin/env python3
"""Recount the chop meter from the CSV, without the Engine, and test the idea.

    python3 verify_meter.py work/dev.csv --start 2019-12-26 --end 2024-01-01 \
        --decisions reports/chop-meter-dev/decisions.jsonl --study

--decisions compares every entry signal with the ones the Engine recorded and exits
with status 1 on any difference. --study runs the random gate and the comparison with
a "three losing trades in a row" gate. Its trades pay a flat 0.1% fee and fill at the
candle close, or with --fills engine halfway from the close to the candle's worst price,
which is how the Engine prices a market order. Its returns are close to the Engine's
in the second mode but not equal, because nothing is rounded to exchange steps.
Standard library only.
"""
import argparse
import csv
import json
import random
import sys
from datetime import datetime, timezone

LOOKBACK = 20
ATR_PERIOD = 14
FEE = 0.001


def millis(day):
    return int(datetime.fromisoformat(day).replace(tzinfo=timezone.utc).timestamp() * 1000)


def load(path, start, end):
    """Candles as (close time, open, high, low, close), prices in whole cents."""
    with open(path, newline="") as handle:
        return [
            (int(row["timestamp"]), *(round(float(row[k]) * 100) for k in ("open", "high", "low", "close")))
            for row in csv.DictReader(handle)
            if start <= int(row["timestamp"]) <= end
        ]


def crossings(bars, level, up):
    """Bars whose close moves to the other side of its own level. A tie keeps the old side."""
    found, side = set(), 0
    for i in range(LOOKBACK, len(bars)):
        gap = 2 * bars[i][4] - level[i]  # levels are doubled, so the midpoint stays whole
        now = (gap > 0) - (gap < 0)
        if now and side and now != side and (now > 0) == up:
            found.add(i)
        side = now or side
    return found


def signals(bars, window, fail_bars):
    """Breakouts, midpoint losses, and the number of failures in the last `window` bars."""
    highs, mids = [0] * len(bars), [0] * len(bars)
    for i in range(LOOKBACK, len(bars)):
        top = max(b[2] for b in bars[i - LOOKBACK:i])
        bottom = min(b[3] for b in bars[i - LOOKBACK:i])
        highs[i], mids[i] = 2 * top, top + bottom
    breakouts, lost = crossings(bars, highs, True), crossings(bars, mids, False)

    failures, latest = [0] * len(bars), None
    for i in range(len(bars)):
        if i in breakouts:
            latest = i
        elif i in lost and latest is not None and i - latest <= fail_bars:
            failures[i], latest = 1, None  # one failure per breakout
    # The Engine reads the meter as a slope over `window` bars, so it starts after that many.
    meter = [sum(failures[i - window + 1:i + 1]) if i >= window else None for i in range(len(bars))]
    return sorted(breakouts), lost, meter


def outcomes(bars, breakouts, lost, worst):
    """What buying each breakout would have done: {entry bar: (exit bar, net return, size)}.

    `worst` is how far market orders fill from the close toward the candle's high or low.
    """
    atr, value = [], 0.0
    for i, (_, _, high, low, _) in enumerate(bars):
        before = bars[i - 1][4] if i else low
        true_range = max(high, before) - min(low, before) if i else high - low
        value += (true_range - value) / min(i + 1, ATR_PERIOD)
        atr.append(value)

    result = {}
    for entry in breakouts:
        price = bars[entry][4]
        bottom = min(b[3] for b in bars[entry - LOOKBACK:entry])
        stop = bottom - 0.5 * atr[entry]
        size = min(0.5, 0.005 * price / (price - bottom))  # share of the balance spent
        for i in range(entry + 1, len(bars)):
            if bars[i][3] <= stop:
                leave = min(stop, bars[i][1])
                break
            if i in lost:
                leave = bars[i][4] - worst * (bars[i][4] - bars[i][3])
                break
        else:
            i, leave = len(bars) - 1, bars[-1][4]
        paid = price + worst * (bars[entry][2] - price)
        gain = (leave * (1 - FEE) - paid * (1 + FEE)) / price
        result[entry] = i, gain, size
    return result


def trade(chosen, result):
    """Take the chosen breakouts one position at a time."""
    balance = peak = 1.0
    drawdown, busy, returns = 0.0, -1, []
    for entry in chosen:
        leave, gain, size = result[entry]
        if entry < busy:
            continue
        busy = leave
        returns.append(gain)
        balance *= 1 + size * gain
        peak = max(peak, balance)
        drawdown = max(drawdown, 1 - balance / peak)
    mean = sum(returns) / len(returns) if returns else 0.0
    return {"trades": len(returns), "return": 100 * (balance - 1), "drawdown": 100 * drawdown, "mean": 100 * mean}


def losing_streak(breakouts, result, length=3):
    """Breakouts whose last `length` finished trades, taken without any gate, all lost."""
    allowed, closed, busy, pending = set(), [], -1, None
    for entry in breakouts:
        if pending and pending[0] <= entry:
            closed.append(pending[1])
            pending = None
        if len(closed) >= length and all(gain < 0 for gain in closed[-length:]):
            allowed.add(entry)
        if entry >= busy:
            busy, gain, _ = result[entry]
            pending = busy, gain
    return allowed


def compare(bars, chosen, path):
    with open(path) as handle:
        events = [json.loads(line) for line in handle]
    ours = {bars[i][0] for i in chosen}
    theirs = {
        int(datetime.fromisoformat(e["at"]).timestamp() * 1000)
        for e in events
        if e["nodeId"] == "buy" and e["kind"] in ("order", "skip")
    }
    print(f"entry signals: Python {len(ours)}, Engine {len(theirs)}, in both {len(ours & theirs)}")
    for stamp in sorted(ours ^ theirs)[:10]:
        at = datetime.fromtimestamp(stamp / 1000, timezone.utc)
        print(f"  only in {'Python' if stamp in ours else 'Engine'}: {at:%Y-%m-%d %H:%M}")
    return ours == theirs


def show(name, stats):
    print(f"  {name:<22}{stats['trades']:>5} trades {stats['return']:>8.2f}% return "
          f"{stats['drawdown']:>6.2f}% drawdown {stats['mean']:>7.3f}% per trade")


def study(bars, breakouts, lost, meter, threshold, worst, runs, seed):
    first = next(i for i, count in enumerate(meter) if count is not None)
    breakouts = [i for i in breakouts if i >= first]
    result = outcomes(bars, breakouts, lost, worst)
    gated = [i for i in breakouts if meter[i] > threshold]
    streak = losing_streak(breakouts, result)

    print(f"trades filled {'halfway to the worst price' if worst else 'at the close'}:")
    base = trade(gated, result)
    show("meter", base)
    show("no gate", trade(breakouts, result))
    show("three losses in a row", trade(sorted(streak), result))

    both = len(streak.intersection(gated))
    print(f"overlap: {len(breakouts)} breakouts, meter allows {len(gated)}, streak allows {len(streak)}, both {both}")
    print(f"  streak is open on {100 * len(streak) / len(breakouts):.1f}% of all breakouts "
          f"and on {100 * both / len(gated):.1f}% of the meter's")

    # Slide the meter's open and closed stretches along the calendar, wrapping at the end.
    gate = [count > threshold for count in meter[first:]]
    rng = random.Random(seed)
    better = {"return": 0, "mean": 0}
    returns = []
    for _ in range(runs):
        shift = rng.randrange(LOOKBACK, len(gate) - LOOKBACK)
        stats = trade([i for i in breakouts if gate[(i - first + shift) % len(gate)]], result)
        returns.append(stats["return"])
        for key in better:
            better[key] += stats[key] >= base[key]
    returns.sort()
    print(f"random gate: {runs} shifts, seed {seed}, median return {returns[runs // 2]:.2f}%, "
          f"5th to 95th percentile {returns[runs // 20]:.2f}% to {returns[-runs // 20]:.2f}%")
    for key, label in (("return", "return"), ("mean", "mean per trade")):
        print(f"  at least as good as the meter on {label}: {better[key]} ({100 * better[key] / runs:.1f}%)")


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("csv")
    parser.add_argument("--start", required=True, type=millis, help="first candle close, YYYY-MM-DD UTC")
    parser.add_argument("--end", required=True, type=millis, help="last candle close, YYYY-MM-DD UTC")
    parser.add_argument("--window", type=int, default=120)
    parser.add_argument("--fail-bars", type=int, default=12)
    parser.add_argument("--threshold", type=float, default=1.5)
    parser.add_argument("--reverse", action="store_true", help="enter when the meter is below the threshold")
    parser.add_argument("--decisions", help="decisions.jsonl from the Engine run")
    parser.add_argument("--study", action="store_true")
    parser.add_argument("--fills", choices=("close", "engine"), default="close")
    parser.add_argument("--runs", type=int, default=1000)
    parser.add_argument("--seed", type=int, default=1)
    args = parser.parse_args()

    bars = load(args.csv, args.start, args.end)
    breakouts, lost, meter = signals(bars, args.window, args.fail_bars)
    chosen = [i for i in breakouts if meter[i] is not None
              and (meter[i] < args.threshold if args.reverse else meter[i] > args.threshold)]
    print(f"{len(bars)} candles, {len(breakouts)} breakouts, {len(chosen)} pass the meter")
    if args.study:
        study(bars, breakouts, lost, meter, args.threshold, 0.5 if args.fills == "engine" else 0.0, args.runs, args.seed)
    if args.decisions and not compare(bars, chosen, args.decisions):
        sys.exit(1)


if __name__ == "__main__":
    main()
