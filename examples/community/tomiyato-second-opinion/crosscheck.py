#!/usr/bin/env python3
"""Derive the trades again from the CSV files, without the Engine, and compare them with the Engine's positions.

Run after reproduce.py, from the repository root. Only the standard library is used.
"""
import csv
import datetime
import json
import math
import pathlib
import sys

WORK = pathlib.Path("second-opinion-work")
HOUR, DAY = 3_600_000, 86_400_000
LOOKBACKS, VOLATILITY_DAYS, STOP_DAYS = (10, 20, 40, 80), 30, 4
FIRST = ["BTC", "ETH", "BNB", "XRP", "LTC", "ADA", "LINK", "SOL"]
SECOND = ["DOGE", "DOT", "AVAX", "ATOM", "TRX", "XLM", "ETC", "BCH"]
RUNS = [("second-opinion", FIRST, "2022-10-12", "2026-12-01"), ("second", SECOND, "2020-10-12", "2026-12-01"),
        ("dev", FIRST, "2017-08-17", "2023-01-01")]


def moment(text):
    return int(datetime.datetime.fromisoformat(text + "T00:00:00+00:00").timestamp() * 1000)


def load(coin, start, end):
    """Hourly bars grouped by the UTC day they belong to. A bar is stamped at its close."""
    days = {}
    with open(WORK / f"{coin}.csv", encoding="utf-8") as file:
        for row in csv.DictReader(file):
            stamp = int(row["timestamp"])
            if start <= stamp <= end:
                bar = (stamp, *(float(row[k]) for k in ("open", "high", "low", "close")))
                days.setdefault((stamp - 1) // DAY, []).append(bar)
    return days


def derive(coins, start, end):
    bars = {coin: load(coin, start, end) for coin in coins}
    close = {coin: {day: hours[-1][4] for day, hours in bars[coin].items()} for coin in coins}
    held, spent, trades = {}, set(), []
    for day in range(start // DAY, end // DAY):
        for coin, (opened, paid, stop) in list(held.items()):
            for stamp, first, _, low, _ in bars[coin].get(day, []):
                if low <= stop:
                    trades.append((coin, opened, paid, stamp, min(first, stop), "stop"))
                    del held[coin]
                    break
        up = {coin: sum(close[coin][day] > close[coin][day - back] for back in LOOKBACKS) for coin in coins
              if day in close[coin] and all(day - back in close[coin] for back in LOOKBACKS)}
        for coin in coins:
            others = sum(count for name, count in up.items() if name != coin)
            wanted = coin in up and up[coin] * 2 > len(LOOKBACKS) and others * 2 > (len(up) - 1) * len(LOOKBACKS)
            if not wanted:
                spent.discard(coin)
                if coin in held and day in bars[coin]:
                    opened, paid, _ = held.pop(coin)
                    stamp, _, _, low, last = bars[coin][day][-1]
                    trades.append((coin, opened, paid, stamp, (last + low) / 2, "signal"))
            elif coin not in held and coin not in spent:
                span = range(day - VOLATILITY_DAYS, day + 1)
                if not all(d in close[coin] for d in span):
                    continue
                normal = math.sqrt(sum((close[coin][d] / close[coin][d - 1] - 1) ** 2 for d in span[1:]) / VOLATILITY_DAYS)
                stamp, _, high, _, last = bars[coin][day][-1]
                # The Engine prices a market order sent on a candle's close halfway to that candle's extreme.
                held[coin] = (stamp, (last + high) / 2, last * (1 - STOP_DAYS * normal))
                spent.add(coin)
    return trades


def compare(name, coins, start, end):
    positions = json.loads((WORK / "reports" / name / "result.json").read_text(encoding="utf-8"))["positions"]
    engine = {(p["marketKey"].split("/")[-1][:-4], p["tsOpened"] // 1_000_000): p for p in positions}
    script = {(trade[0], trade[1]): trade for trade in derive(coins, moment(start), moment(end))}
    both = engine.keys() & script.keys()
    late = [round((engine[k]["tsClosed"] / 1e6 - script[k][3]) / HOUR) for k in both]
    entry = sorted(abs(engine[k]["avgPxOpen"] / script[k][2] - 1) for k in both)
    exit_ = [abs(engine[k]["avgPxClose"] / script[k][4] - 1) for k, hours in zip(both, late) if hours == 0]
    print(f"{name}: Engine {len(engine)}, script {len(script)}, same coin and hour of entry {len(both)}\n"
          f"  exits: same hour {late.count(0)}, later in the Engine {sum(h > 0 for h in late)} (at most {max(late)} h), "
          f"earlier {sum(h < 0 for h in late)}; by stop {sum(t[5] == 'stop' for t in script.values())}\n"
          f"  price differences: entry at most {entry[-1]:.3%}, exit in the same hour at most {max(exit_):.3%}")
    return len(engine) == len(positions) == len(script) == len(both) and min(late) >= 0


if __name__ == "__main__":
    sys.exit(0 if all([compare(*run) for run in RUNS]) else 1)
