#!/usr/bin/env python3
"""Checks this entry without using any Engine code, and prints every figure the README quotes.

  python3 verify.py --prints data/dollar-clock/prints.csv --reports data/dollar-clock/reports

1. Rebuilds the value bars and the hourly bars from the prints and replays the rule on them. Every order (side, type,
   quantity, stop price, status, fill price, times), every fill, every fee and every equity point of every run is
   compared with the Engine's result.json.
2. Compares the fresh reports with the committed result.json files, timing fields aside.
3. Prints the bar statistics, the grid, the selected cells, the holdout comparison and its bootstrap interval.

Exits 1 on any mismatch. --stage quick needs only the two committed holdout runs and takes the grid from grid-summary.csv.
--stage tuning uses the tuning grid only and never opens a holdout report.
--write-summary writes grid-summary.csv instead of comparing with it.

Standard library only. Money is held in integers: price in cents, size in 0.00001 BTC, cash in 0.00000001 USDT.
"""
import argparse
import bisect
import csv
import json
import math
import random
import sys
from datetime import datetime, timezone
from decimal import Decimal
from pathlib import Path

HERE = Path(__file__).resolve().parent
HOUR, DAY = 3_600_000_000, 86_400_000_000
PERIODS = {"tuning": ("2024-06-01", "2026-06-01"), "holdout": ("2026-06-01", "2026-12-01")}
ARMS = {"strategy.json": "value", "strategy-hourly-control.json": "hourly"}
GRID_N, GRID_K = (20, 40, 55), (10, 20)
BLOCK, RESAMPLES, SEED = 7, 10_000, 20261224
TIMING = {"runStarted", "runFinished", "elapsedSeconds"}
CSV_FIELDS = ["period", "clock", "N", "K", "trades", "winners", "win_rate_pct", "profit_factor", "gross_pnl", "fees", "net_pnl",
              "return_pct", "engine_max_drawdown_pct", "max_drawdown_pct", "time_in_market_pct", "stop_exits", "channel_exits", "end_exits", "capped_entries",
              "worst_trade_pct_of_balance"]
failures = []


def check(ok, text):
    print(("PASS  " if ok else "FAIL  ") + text)
    if not ok:
        failures.append(text)


def micros(day):
    return int(datetime.fromisoformat(day).replace(tzinfo=timezone.utc).timestamp()) * 1_000_000


def scaled(text, digits):
    value = Decimal(str(text)).scaleb(digits)
    if value != value.to_integral_value():
        sys.exit(f"{text} has more than {digits} decimals")
    return int(value)


# ----- Data and bars -----

def read_prints(path):
    times, prices, sizes = [], [], []
    with open(path, newline="") as handle:
        for row in csv.DictReader(handle):
            times.append(int(row["timestamp"]))
            prices.append(scaled(row["price"], 2))
            sizes.append(scaled(row["size"], 5))
    return times, prices, sizes


class Bars:
    """The bars one run sees. at[i] is the print whose price is the close of bar i, time[i] is the bar's timestamp."""

    def __init__(self):
        self.time, self.at, self.high, self.low, self.close = [], [], [], [], []
        self.built = self.hidden = self.multi = self.large = 0

    def add(self, time, at, high, low, close):
        self.built += 1
        if self.time and self.time[-1] == time:
            self.hidden += 1  # The document evaluates one bar per timestamp; the later ones never reach it.
            return
        for target, value in zip((self.time, self.at, self.high, self.low, self.close), (time, at, high, low, close)):
            target.append(value)


def value_bars(times, prices, sizes, step):
    """One bar per `step` USDT traded. A print that crosses the threshold is split; its rest opens the next bar."""
    bars, threshold, progress, high, low = Bars(), step * 10_000_000, 0, None, None
    for i, price in enumerate(prices):
        rest, closed = price * sizes[i], 0
        bars.large += rest > threshold
        while rest > 0:
            take = min(threshold - progress, rest)
            high, low = (price, price) if high is None else (max(high, price), min(low, price))
            progress, rest = progress + take, rest - take
            if progress == threshold:
                bars.add(times[i], i, high, low, price)
                progress, high, low, closed = 0, None, None, closed + 1
        bars.multi += closed > 1
    return bars


def hourly_bars(times, prices, end):
    bars, first = Bars(), 0
    for i in range(1, len(times) + 1):
        if i == len(times) or times[i] // HOUR != times[first] // HOUR:
            close_time = (times[first] // HOUR + 1) * HOUR
            if close_time <= end:
                bars.add(close_time, i - 1, max(prices[first:i]), min(prices[first:i]), prices[i - 1])
            first = i
    return bars


# ----- The rule -----

def fee(size, price):
    """0.1% of the traded value, rounded to 8 decimals, halves to even."""
    whole, rest = divmod(size * price, 100)
    return whole + (rest > 50 or (rest == 50 and whole % 2 == 1))


def replay(times, prices, bars, n, k, end):
    """The README's rules table, from scratch. Returns orders, fills, trades and two equity curves.

    `equity` values an open position at every print. `engine_equity` values it at the close of the last finished bar, which is
    what the Engine does when a run has trades but no quotes, so that curve can be compared with result.json point by point.
    """
    cash, held, stop, size_at_entry = 100_000 * 10 ** 8, 0, 0, None
    orders, fills, trades, equity, engine_equity = [], [], [], [], []
    mark = 0
    was_above = was_below = False
    missed = 0
    next_print = 0

    def trade(side, size, i, time):
        nonlocal cash, held
        paid = fee(size, prices[i])
        cash += (-1 if side == "buy" else 1) * size * prices[i] * 10 - paid
        held += size if side == "buy" else -size
        fills.append((time, side, size, prices[i], paid))

    def leave(kind, i, time):
        nonlocal size_at_entry
        size = held
        trade("sell", size, i, time)
        entry = size_at_entry
        size_at_entry = None
        if kind == "stop":
            orders[-1].update(status="filled", price=prices[i], filled=time)
        else:
            orders[-1].update(status="canceled")
            orders.append(dict(side="sell", type="market", size=size, stop=None, status="filled", price=prices[i], created=time, filled=time))
        trades.append(dict(entry, closed=time, kind=kind, before=entry["before"], net=cash - entry["before"]))

    def walk(until):
        """Moves through the prints up to and including `until`, triggering the resting stop where one is reached."""
        nonlocal next_print
        while next_print <= until:
            i = next_print
            if held and prices[i] <= stop:
                leave("stop", i, times[i])
            equity.append(cash + held * prices[i] * 10)
            engine_equity.append(cash + held * mark * 10)
            next_print += 1

    for b, i in enumerate(bars.at):
        walk(i)
        above = below = False
        if b >= n:
            above = bars.close[b] > max(bars.high[b - n:b])
        if b >= k:
            floor = min(bars.low[b - k:b])
            below = bars.close[b] < floor
        time = bars.time[b]
        if above and not held:
            if was_above:
                missed += 1  # The Engine's order node acts when the condition turns true, not while it stays true.
            else:
                by_risk = cash // (1000 * (prices[i] - floor))
                by_cap = cash // (20 * prices[i])
                size, before, stop = min(by_risk, by_cap), cash, floor
                trade("buy", size, i, time)
                size_at_entry = dict(opened=time, before=before, capped=by_cap < by_risk)
                orders.append(dict(side="buy", type="market", size=size, stop=None, status="filled", price=prices[i], created=time, filled=time))
                orders.append(dict(side="sell", type="stopMarket", size=size, stop=floor, status="open", price=None, created=time, filled=None))
        elif below and not was_below and held:
            leave("channel", i, time)
        was_above, was_below, mark = above, below, bars.close[b]
        if time == times[i]:
            equity[i] = engine_equity[i] = cash + held * mark * 10
    walk(len(prices) - 1)
    if held:
        leave("end", len(prices) - 1, end)
    return dict(orders=orders, fills=fills, trades=trades, equity=equity, engine_equity=engine_equity, cash=cash, missed=missed)


# ----- The Engine's side -----

def compare(result, mine, times):
    """Every order, fill and equity point of one result.json against the replay. Returns counts and differences."""
    number = lambda order_id: int(order_id.rsplit("-", 1)[1])
    differences = []
    theirs = sorted(result["orders"], key=lambda order: number(order["clientOrderId"]))
    counts = dict(entries=0, stops=0, sizes=0, fills=0, points=0)
    if len(theirs) != len(mine["orders"]):
        differences.append(f"{len(theirs)} orders in the Engine, {len(mine['orders'])} in the replay")
    for engine, own in zip(theirs, mine["orders"]):
        got = dict(side=engine["side"], type=engine["type"], size=scaled(engine["quantity"], 5),
                   stop=scaled(engine["triggerPrice"], 2) if "triggerPrice" in engine else None, status=engine["status"],
                   price=scaled(engine["avgPx"], 2) if engine.get("avgPx") is not None else None, created=engine["createdTime"] // 1000,
                   filled=engine["tsLast"] // 1000 if engine["status"] == "filled" else None)
        if got != own:
            differences.append(f"order {engine['clientOrderId']}: Engine {got}, replay {own}")
        counts["entries"] += got["side"] == "buy"
        counts["stops"] += got["type"] == "stopMarket"
        counts["sizes"] += got["side"] == "buy"
    if len(result["fills"]) != len(mine["fills"]):
        differences.append(f"{len(result['fills'])} fills in the Engine, {len(mine['fills'])} in the replay")
    for engine, own in zip(result["fills"], mine["fills"]):
        got = (engine["eventTime"] // 1000, engine["side"], scaled(engine["lastQty"], 5), scaled(engine["lastPx"], 2), scaled(engine["commission"].split()[0], 8))
        if got != own:
            differences.append(f"fill {engine['tradeId']}: Engine {got}, replay {own}")
        counts["fills"] += 1
    curve = equity_points(result)
    for (time, value), own_time, own in zip(curve, times, mine["engine_equity"]):
        if time != own_time or abs(value * 1e8 - own) > 100:
            differences.append(f"equity at {time}: Engine {value}, replay {own / 1e8}")
        counts["points"] += 1
    # The Engine adds one point at the end of the period, after closing any open position.
    if len(curve) != len(times) + 1 or abs(curve[-1][1] * 1e8 - mine["cash"]) > 100:
        differences.append(f"{len(curve)} equity points for {len(times)} prints, last {curve[-1]}")
    usdt = next(c for c in result["currencies"] if c["currency"] == "USDT")
    if abs(usdt["endingBalance"] * 1e8 - mine["cash"]) > 100:
        differences.append(f"final balance: Engine {usdt['endingBalance']}, replay {mine['cash'] / 1e8}")
    return counts, differences


def equity_points(result):
    points = result["equityCurves"]["USDT"]
    keys = list(points[0])
    return [(point[keys[0]] // 1000, float(point[keys[1]])) for point in points]


def summarize(period, clock, n, k, result, mine, span):
    usdt = next(c for c in result["currencies"] if c["currency"] == "USDT")
    pnl = [float(p["realizedPnl"].split()[0]) for p in result["positions"]]
    held = sum(p["tsClosed"] - p["tsOpened"] for p in result["positions"]) / 1000
    kinds = [t["kind"] for t in mine["trades"]]
    return dict(zip(CSV_FIELDS, [
        period, clock, n, k, len(pnl), sum(p > 0 for p in pnl), f"{100 * sum(p > 0 for p in pnl) / len(pnl):.1f}", f"{usdt['profitFactor']:.4f}",
        f"{usdt['totalPnl'] + usdt['totalCommissions']:.2f}", f"{usdt['totalCommissions']:.2f}", f"{usdt['totalPnl']:.2f}", f"{usdt['returnPercent']:.2f}",
        f"{usdt['maxDrawdownPercent']:.2f}", f"{drawdown(mine['equity'] + [mine['cash']]):.2f}", f"{100 * held / span:.1f}", kinds.count("stop"), kinds.count("channel"), kinds.count("end"),
        sum(t["capped"] for t in mine["trades"]), f"{min(100 * t['net'] / t['before'] for t in mine['trades']):.2f}"]))


def drawdown(equity):
    """Largest fall from a peak, in percent of that peak, with open positions valued at every print."""
    peak, worst = 100_000 * 10 ** 8, 0.0
    for value in equity:
        peak = max(peak, value)
        worst = max(worst, 100 * (peak - value) / peak)
    return worst


def select(rows):
    """Highest mean profit factor over a cell and its grid neighbours. Ties go to the smaller N, then the smaller K."""
    factor = {(row["N"], row["K"]): float(row["profit_factor"]) for row in rows}
    score = {}
    for a, n in enumerate(GRID_N):
        for b, k in enumerate(GRID_K):
            cells = [(n, k), (n, GRID_K[1 - b])] + [(GRID_N[c], k) for c in (a - 1, a + 1) if 0 <= c < len(GRID_N)]
            score[n, k] = sum(factor[cell] for cell in cells) / len(cells)
    return min(score, key=lambda cell: (-score[cell], cell)), score


# ----- Statistics -----

def moments(values):
    n, mean = len(values), math.fsum(values) / len(values)
    centred = [v - mean for v in values]
    m2, m3, m4 = (math.fsum(c ** p for c in centred) / n for p in (2, 3, 4))
    skew, kurtosis = m3 / m2 ** 1.5, m4 / m2 ** 2 - 3
    lag1 = math.fsum(a * b for a, b in zip(centred, centred[1:])) / (m2 * n)
    return dict(n=n, skew=skew, kurtosis=kurtosis, jb=n / 6 * (skew ** 2 + kurtosis ** 2 / 4), lag1=lag1)


def bar_statistics(bars, start, end):
    days = [0] * ((end - start) // DAY)
    for time in bars.time:
        days[(time - 1 - start) // DAY] += 1
    returns = [math.log(b / a) for a, b in zip(bars.close, bars.close[1:])]
    mean = sum(days) / len(days)
    return dict(moments(returns), mean=mean, low=min(days), high=max(days), sd=math.sqrt(sum((d - mean) ** 2 for d in days) / len(days)))


def daily_pnl(points, start, end):
    """Change in equity between consecutive 00:00 UTC marks. A mark is the last equity point at or before midnight."""
    times = [time for time, _ in points]
    marks = [100_000.0] + [points[bisect.bisect_right(times, day) - 1][1] for day in range(start + DAY, end + 1, DAY)]
    return [b - a for a, b in zip(marks, marks[1:])]


def bootstrap(values):
    """Moving-block bootstrap of the mean: 95% percentile interval."""
    rng, n = random.Random(SEED), len(values)
    blocks = math.ceil(n / BLOCK)
    means = []
    for _ in range(RESAMPLES):
        sample = []
        for _ in range(blocks):
            first = rng.randrange(n - BLOCK + 1)
            sample += values[first:first + BLOCK]
        means.append(math.fsum(sample[:n]) / n)
    means.sort()
    return means[int(0.025 * RESAMPLES)], means[int(0.975 * RESAMPLES) - 1]


# ----- Putting it together -----

def load(path):
    with open(path) as handle:
        return json.load(handle)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--prints", required=True, type=Path)
    parser.add_argument("--reports", required=True, type=Path)
    parser.add_argument("--stage", choices=["quick", "tuning", "all"], default="all")
    parser.add_argument("--write-summary", action="store_true")
    args = parser.parse_args()

    step = load(HERE / "strategy.json")["candleSeriesDefinitions"][0]["step"]
    times, prices, sizes = read_prints(args.prints)
    data = {}
    for period, (first, last) in PERIODS.items():
        start, end = micros(first), micros(last)
        a, b = bisect.bisect_left(times, start), bisect.bisect_left(times, end)
        data[period] = dict(start=start, end=end, times=times[a:b], prices=prices[a:b], sizes=sizes[a:b])
    periods = ["tuning"] if args.stage == "tuning" else list(PERIODS)

    tuning = data["tuning"]
    traded = sum(p * s for p, s in zip(tuning["prices"], tuning["sizes"])) / 10 ** 7
    per_bar = traded / ((tuning["end"] - tuning["start"]) // DAY) / 24
    print(f"\nTuning period: {traded:,.0f} USDT traded. 24 bars a day need {per_bar:,.0f} USDT per bar.")
    check(step == round(per_bar / 1e6) * 1_000_000, f"the step in strategy.json is that number to the nearest million: {step:,}")

    print("\nBARS\nperiod   clock     built  same-time  used   mean/day  min  max    sd     skew  ex.kurtosis  Jarque-Bera   JB/n  lag-1 autocorr.  2/sqrt(n)")
    for period in periods:
        d = data[period]
        d["value"] = value_bars(d["times"], d["prices"], d["sizes"], step)
        d["hourly"] = hourly_bars(d["times"], d["prices"], d["end"])
        for clock in ("value", "hourly"):
            bars, s = d[clock], bar_statistics(d[clock], d["start"], d["end"])
            print(f"{period:8} {clock:7} {bars.built:7} {bars.hidden:10} {len(bars.time):5} {s['mean']:10.2f} {s['low']:4} {s['high']:4} {s['sd']:5.1f} "
                  f"{s['skew']:8.3f} {s['kurtosis']:12.2f} {s['jb']:12,.0f} {s['jb'] / s['n']:6.1f} {s['lag1']:+16.4f} {2 / math.sqrt(s['n']):10.4f}")
        v = d["value"]
        print(f"         prints larger than one step: {v.large}; prints that closed two or more value bars: {v.multi} of {len(d['times'])}")
        print(f"         BTC bought at the first print and held to the last, no fees: {100 * (d['prices'][-1] / d['prices'][0] - 1):+.2f}%")

    print("\nREPLAY (Engine result against an independent recalculation)")
    totals = dict(runs=0, entries=0, stops=0, sizes=0, fills=0, points=0, missed=0)
    rows, reports = [], {}

    def examine(period, clock, n, k, path):
        d = data[period]
        result = load(path)
        mine = replay(d["times"], d["prices"], d[clock], n, k, d["end"])
        counts, differences = compare(result, mine, d["times"])
        check(not differences, f"{path.parent.name}: {period} {clock} N={n} K={k}: {counts['entries']} entries, {counts['stops']} stop prices, "
              f"{counts['sizes']} sizes, {len(result['orders'])} orders, {counts['fills']} fills, {counts['points']} equity points")
        for line in differences[:5]:
            print("      " + line)
        for key, value in dict(counts, runs=1, missed=mine["missed"]).items():
            totals[key] += value
        return result, mine

    for period, name in (("tuning", "tuning.json"), ("holdout", "holdout-grid.json")):
        if period not in periods or args.stage == "quick":
            continue
        batch = load(HERE / name)
        documents, entry, leave = (sweep["values"] for sweep in batch["sweeps"])
        cells = [(document, int(n), int(k)) for document in documents for n in entry for k in leave]
        for index, (document, n, k) in enumerate(cells):
            clock = ARMS[Path(document).name]
            result, mine = examine(period, clock, n, k, args.reports / f"{batch['run']['engine']['runId']}-{index:03d}" / "result.json")
            rows.append(summarize(period, clock, n, k, result, mine, data[period]["end"] - data[period]["start"]))

    primary = {}
    if args.stage != "tuning":
        for clock, folder in (("value", HERE), ("hourly", HERE / "hourly-control")):
            config = load(folder / "backtest.json")
            overrides = config["strategies"][0]["payload"]["parameterOverrides"]
            cell = int(overrides["entryLookback"]), int(overrides["exitLookback"])
            fresh = args.reports / config["engine"]["runId"] / "result.json"
            result, mine = examine("holdout", clock, *cell, fresh)
            committed = load(folder / "result.json")
            same = {k: v for k, v in result.items() if k not in TIMING} == {k: v for k, v in committed.items() if k not in TIMING}
            check(same, f"the fresh {fresh.parent.name} equals the committed {(folder / 'result.json').relative_to(HERE)} in every non-timing field")
            primary[clock] = dict(cell=cell, result=result, mine=mine)
            frames = fresh.with_name("frames.json")
            if frames.exists():
                decisions = [json.loads(line) for line in open(fresh.with_name("decisions.jsonl"))]
                seen, bars, capped = load(frames)["barFrames"], len(data["holdout"][clock].time), sum(t["capped"] for t in mine["trades"])
                notes = sum(line["message"].startswith("sizing capped") for line in decisions)
                check(seen == bars and notes == capped, f"frames.json: the document evaluated {seen} bars; decisions.jsonl: the 50% cap bound {notes} times")
            gaps = [100 * (o["stop"] / o["price"] - 1) for o in mine["orders"] if o["stop"] and o["status"] == "filled"]
            print(f"      {len(gaps)} stops filled, on average {sum(gaps) / len(gaps):.3f}% and at most {max(gaps):.3f}% below the stop price")
    print(f"Total: {totals['runs']} runs, {totals['entries']} entry triggers, {totals['stops']} stop prices, {totals['sizes']} order sizes, "
          f"{totals['fills']} fills with fees and {totals['points']} equity points compared.")
    print(f"Breakout bars ignored while flat because the bar before was a breakout too: {totals['missed']}")

    print("\nGRID")
    if rows:
        print("\n".join("  ".join(str(value) for value in line) for line in [CSV_FIELDS] + [list(row.values()) for row in rows]))
    summary = HERE / "grid-summary.csv"
    if args.write_summary and args.stage != "quick":
        with open(summary, "w", newline="") as handle:
            writer = csv.DictWriter(handle, CSV_FIELDS, lineterminator="\n")
            writer.writeheader()
            writer.writerows(rows)
        print(f"wrote {summary.name}")
    with open(summary, newline="") as handle:
        committed = [dict(row, N=int(row["N"]), K=int(row["K"])) for row in csv.DictReader(handle) if row["period"] in periods]
    if args.stage == "quick":
        rows = committed
        print("grid not rerun; the selection below uses the committed grid-summary.csv")
    else:
        text = lambda table: [{key: str(value) for key, value in row.items()} for row in table]
        check(text(committed) == text(rows), "grid-summary.csv is reproduced exactly")

    print("\nSELECTION (tuning period, mean profit factor over the cell and its neighbours)")
    chosen = {}
    for clock in ("value", "hourly"):
        chosen[clock], score = select([row for row in rows if row["period"] == "tuning" and row["clock"] == clock])
        print(f"{clock:7} " + "  ".join(f"{n}/{k}: {value:.4f}" for (n, k), value in score.items()) + f"  -> N={chosen[clock][0]} K={chosen[clock][1]}")

    if args.stage != "tuning":
        for clock in primary:
            check(primary[clock]["cell"] == chosen[clock], f"the {clock} holdout configuration uses the selected cell")
        d = data["holdout"]
        curves = {"every print": {}, "Engine curve": {}}
        for clock, run in primary.items():
            curve = [(time, value / 1e8) for time, value in zip(d["times"], run["mine"]["equity"])] + [(d["end"], run["mine"]["cash"] / 1e8)]
            curves["every print"][clock] = daily_pnl(curve, d["start"], d["end"])
            curves["Engine curve"][clock] = daily_pnl(equity_points(run["result"]), d["start"], d["end"])
        print(f"\nHOLDOUT, SELECTED CELLS: daily P&L, value minus hourly. 95% interval of the mean, blocks of {BLOCK} days, {RESAMPLES} resamples, seed {SEED}")
        for name in ("Engine curve", "every print"):  # the last one is the primary test
            difference = [a - b for a, b in zip(curves[name]["value"], curves[name]["hourly"])]
            low, high = bootstrap(difference)
            print(f"positions valued at {name:12}: {len(difference)} days, mean {math.fsum(difference) / len(difference):+.2f} USDT a day, "
                  f"total {math.fsum(difference):+.2f} USDT, interval {low:+.2f} to {high:+.2f}")
        print("Verdict: " + ("DIFFERENT, the interval excludes 0" if low > 0 or high < 0 else "INCONCLUSIVE, the interval contains 0"))

    print(f"\n{'ALL CHECKS PASSED' if not failures else str(len(failures)) + ' CHECK(S) FAILED'}")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
