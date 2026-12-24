"""Replays the rule on the same candles without any Engine code, and compares every fill with the Engine's.

    python examples/community/NishaadG-after-the-fed/check.py [result.json]

Run fetch_data.py first. It also runs the rule on the weeks before and after each meeting, shows how much those averages
can be trusted, and adds up what funding would have cost. Exit code 1 means something did not match.
"""
import csv
import datetime as dt
import json
import pathlib
import random
import statistics
import sys
from decimal import ROUND_DOWN, ROUND_HALF_EVEN, Decimal as D

from fetch_data import DATA, HERE, STEP, meetings, statement

MINUTE = 60_000
WATCH, WINDOW, CLOSE_AFTER = 90 * MINUTE, 360 * MINUTE, 1440 * MINUTE
RISK, LEVERAGE, FEE, START, TICK = D("0.005"), D(1), D("0.0005"), D(100_000), D("0.1")
SEED, DRAWS = 1, 10_000


def load(name):
    """Until early 2022 Binance quoted this contract in cents. The Engine's import rounds those prices to today's 0.1 tick."""
    with open(DATA / name, encoding="utf-8") as f:
        return {int(r["timestamp"]): {k: D(r[k]).quantize(TICK, ROUND_HALF_EVEN) for k in ("open", "high", "low", "close")} for r in csv.DictReader(f)}


def market(bar, side):
    """The Engine's estimate for a market order at a candle's close: halfway to the extreme the order pushes towards."""
    far = bar["high"] if side == 1 else bar["low"]
    return (bar["close"] + (far - bar["close"]) / 2).quantize(TICK, ROUND_HALF_EVEN)


def trade(bars, at):
    """The one trade after a statement, or None. Times are candle closes in milliseconds."""
    watch = [bars[t] for t in range(at + STEP, at + WATCH + STEP, STEP)]
    high, low = max(b["high"] for b in watch), min(b["low"] for b in watch)
    for t in range(at + WATCH + STEP, at + WATCH + WINDOW + STEP, STEP):
        close = bars[t]["close"]
        if low <= close <= high:
            continue
        side = 1 if close > high else -1
        found = {"in": t, "side": side, "close": close, "stop": low if side == 1 else high, "entry": market(bars[t], side)}
        for u in range(t + STEP, at + CLOSE_AFTER + STEP, STEP):
            b = bars[u]
            if side * (b["open"] - found["stop"]) <= 0:
                return found | {"out": u, "exit": b["open"], "why": "stop"}
            if (b["low"] <= found["stop"]) if side == 1 else (b["high"] >= found["stop"]):
                return found | {"out": u, "exit": found["stop"], "why": "stop"}
        return found | {"out": u, "exit": market(b, -side), "why": "time"}
    return None


def replay(name, days, weeks=0):
    """Every trade with its size and result, starting from the same balance."""
    bars, balance, done = load(name), START, []
    for day in days:
        at = statement(day, weeks)
        x = trade(bars, at) if at + CLOSE_AFTER in bars else None
        if x is None:
            continue
        wanted, most = balance * RISK / abs(x["close"] - x["stop"]), balance * LEVERAGE / x["close"]
        size = min(wanted, most).quantize(D("0.001"), ROUND_DOWN)
        gross = x["side"] * (x["exit"] - x["entry"]) * size
        fees = FEE * size * (x["entry"] + x["exit"])
        ideal = x["side"] * ((x["exit"] if x["why"] == "stop" else bars[x["out"]]["close"]) - x["close"]) * size
        done.append(x | {"day": day, "size": size, "net": gross - fees, "fees": fees, "slip": ideal - gross, "start": balance, "cut": most < wanted})
        balance += gross - fees
    return done


def first_minutes(name, days, weeks=0):
    """The median range of the first 15 minutes after a statement, in percent of the price they started at."""
    bars, ranges = load(name), []
    for day in days:
        first = [bars[statement(day, weeks) + i * STEP] for i in (1, 2, 3)]
        ranges.append((max(b["high"] for b in first) - min(b["low"] for b in first)) / first[0]["open"] * 100)
    return statistics.median(ranges)


def in_r(trades):
    """What each trade made or lost, in units of the amount at risk."""
    return [x["net"] / (x["size"] * abs(x["close"] - x["stop"])) for x in trades]


def line(name, trades):
    n, r = len(trades), in_r(trades)
    width = statistics.median(abs(x["close"] - x["stop"]) / x["close"] for x in trades) * 100
    print(f"  {name:22} {n:3} trades  {sum(v > 0 for v in r):3} won  {sum(x['why'] == 'stop' for x in trades):3} stopped  "
          f"{sum(x['net'] for x in trades):+10.2f} USDT  {sum(r) / n:+.3f} R a trade  stop {width:.2f}% away")


def interval(r, less=(D(0),)):
    """A 95% bootstrap interval for the average of r, or for that average less another one. Each draw picks as many trades
    again, at random and with repeats."""
    dice = random.Random(SEED)
    draws = sorted(sum(dice.choices(r, k=len(r))) / len(r) - sum(dice.choices(less, k=len(less))) / len(less) for _ in range(DRAWS))
    return f"95% interval {draws[DRAWS // 40]:+.2f} to {draws[-DRAWS // 40 - 1]:+.2f} R"


def trust(trades):
    r = in_r(trades)
    best = trades[r.index(max(r))]
    print(f"{'':26}{interval(r)}, without the best trade {(sum(r) - max(r)) / (len(r) - 1):+.3f} R")
    print(f"{'':26}best trade {best['day']}, {best['net']:+.2f} USDT, {max(r):+.2f} R{', cut by the 1x limit' if best['cut'] else ''}")


def compare(trades, path):
    result = json.loads(path.read_text(encoding="utf-8"))
    wanted = [(x[t], s * x["side"], x["size"], x[p]) for x in trades for t, s, p in (("in", 1, "entry"), ("out", -1, "exit"))]
    got = [(f["eventTime"] // 1_000_000, 1 if f["side"] == "buy" else -1, D(f["lastQty"]), D(f["lastPx"])) for f in result["fills"]]
    wrong = [(w, g) for w, g in zip(wanted, got) if w != g]
    for w, g in wrong[:5]:
        print("  replay", *w, " Engine", *g)
    fees = sum(D(f["commission"].split()[0]) for f in result["fills"])
    end = D(str(result["accounts"][-1]["total"]))
    mine = START + sum(x["net"] for x in trades)
    same = not wrong and len(wanted) == len(got) and abs(end - mine) < D("0.00001") and abs(fees - sum(x["fees"] for x in trades)) < D("0.00001")
    print(f"{len(got) - len(wrong)} of {len(wanted)} fills match on time, side, size and price. Final balance: Engine {end:.8f}, replay {mine:.8f}")
    return same


def main():
    days = meetings()
    config = json.loads((HERE / "backtest.json").read_text(encoding="utf-8"))
    times = [round(dt.datetime.fromisoformat(t).timestamp() * 1000) for t in config["strategies"][0]["payload"]["statements"]]
    ok = times == [statement(d) for d in days]
    print("The times in backtest.json are 14:00 in New York on the dates in meetings.txt:", "yes" if ok else "NO")

    fed = replay("meetings.csv", days)
    ok &= compare(fed, pathlib.Path(sys.argv[1]) if len(sys.argv) > 1 else HERE / "result.json")

    before, after = replay("week-before.csv", days, -1), replay("week-after.csv", days, 1)
    print("\nAfter fees and slippage")
    line("Fed meetings", fed)
    trust(fed)
    line("  2021 to 2023", [x for x in fed if x["day"] < "2024"])
    line("  2024 to 2026", [x for x in fed if x["day"] >= "2024"])
    line("  bought", [x for x in fed if x["side"] == 1])
    line("  sold", [x for x in fed if x["side"] == -1])
    line("one week before", before)
    trust(before)
    line("one week after", after)
    trust(after)
    print(f"  Fed meetings less one week before: {sum(in_r(fed)) / len(fed) - sum(in_r(before)) / len(before):+.3f} R a trade, "
          f"{interval(in_r(fed), in_r(before))}")

    gross = sum(x["net"] + x["fees"] + x["slip"] for x in fed)
    bars = load("meetings.csv")
    with open(DATA / "funding.csv", encoding="utf-8") as f:
        rates = [(int(r["timestamp"]), D(r["rate"])) for r in csv.DictReader(f)]
    funding = sum(x["side"] * x["size"] * bars[t]["close"] * rate for x in fed for t, rate in rates if x["in"] < t < x["out"])
    print(f"\nBefore costs {gross:+.2f}, slippage {-sum(x['slip'] for x in fed):+.2f}, fees {-sum(x['fees'] for x in fed):+.2f}, "
          f"total {sum(x['net'] for x in fed):+.2f} USDT")
    print(f"Funding the Engine run does not charge: {-funding:+.2f} USDT")
    print("Median range of the first 15 minutes: "
          f"Fed {first_minutes('meetings.csv', days):.2f}%, week before {first_minutes('week-before.csv', days, -1):.2f}%, "
          f"week after {first_minutes('week-after.csv', days, 1):.2f}%")
    print(f"Trades cut by the 1x limit: Fed {sum(x['cut'] for x in fed)}, week before {sum(x['cut'] for x in before)}, "
          f"week after {sum(x['cut'] for x in after)}. Closest Fed stop: {min(abs(x['close'] - x['stop']) / x['close'] for x in fed) * 100:.2f}% away")
    print("No candle closed outside the range:", *sorted(set(days) - {x["day"] for x in fed}))
    lost = [-x["net"] / x["start"] * 100 for x in fed if x["why"] == "stop"]
    print(f"Stopped Fed trades lost {min(lost):.2f}% to {max(lost):.2f}% of the balance")
    worst = min(fed, key=lambda x: x["net"])
    print(f"Worst trade: {worst['day']}, {worst['net']:+.2f} USDT, {worst['net'] / worst['start'] * 100:+.2f}% of the balance")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
