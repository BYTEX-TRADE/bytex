"""Reconstruct the expected trades from public CSVs without using engine indicators."""
import csv
from datetime import datetime, timedelta, timezone
from decimal import Decimal as D
import json
from pathlib import Path

EX = Path(__file__).resolve().parent
DAY = timedelta(days=1)
ASSETS = "ETH BNB LTC XRP ADA LINK".split()


def load(folder, names):
    prices = {}
    for a in names:
        with (folder / (a + "USDT.csv")).open() as file:
            prices[a] = {datetime.fromisoformat(r[0]).date() + DAY: D(r[4]) for r in csv.reader(file)}
    return prices


def date_of(ns):
    return datetime.fromtimestamp(ns // 10**9, timezone.utc).date()


def rank(prices, t, length):
    ordered = []
    for name, series in prices.items():
        history = [series[t - DAY * i] for i in range(length + 1)]
        movement = history[0] - history[-1]
        if movement > 0:
            distance = sum(abs(a - b) for a, b in zip(history, history[1:]))
            ordered.append((name, movement / distance))
    return [name for name, _ in sorted(ordered, key=lambda item: -item[1])]


def expected(prices, start, end, breadth=3, weekday=0, delay=1, length=60):
    t = start
    owned = set()
    events = []
    while t + DAY * delay < end:
        if t.weekday() == weekday:
            leaders = rank(prices, t, length)
            goal = set(leaders[:2]) if len(leaders) >= breadth else set()
            for a in owned ^ goal:
                events.append((t + DAY * delay, a, "buy" if a in goal else "sell"))
            owned = goal
        t += DAY
    return sorted(events + [(end, name, "sell") for name in owned])


def read(path):
    return json.loads(path.read_text(), parse_float=D)


def stable(report):
    return {k: v for k, v in report.items() if k not in
            ("runId", "runStarted", "runFinished", "elapsedSeconds")}


def verify():
    prices = load(EX / "obj", ASSETS)
    reference = read(EX / "result.json")
    for key in ("test", "repeat", "reverse", "stress", "dev", "ungated"):
        report = read(EX / "obj" / key / ("path-" + key) / "result.json")
        dev = key == "dev"
        start = datetime(2020, 4, 1).date() if dev else datetime(2024, 1, 1).date()
        end = datetime(2024, 1, 1).date() if dev else datetime(2026, 11, 30).date()
        events = expected(prices, start, end, 1 if key == "ungated" else 3)
        cash, actual = D(10000), []
        units = dict.fromkeys(ASSETS, D(0))
        for fill in report["fills"]:
            name = fill["marketKey"].split("/")[-1].removesuffix("USDT")
            actual.append((date_of(fill["eventTime"]), name, fill["side"]))
            qty = D(fill["lastQty"]) * (1 if fill["side"] == "buy" else -1)
            units[name] += qty
            cash -= qty * D(fill["lastPx"]) + D(fill["commission"].split()[0])
            assert units[name] >= 0 and cash >= 0
        assert events == sorted(actual) and not any(units.values())
        assert not report["faultedStrategies"] and not report["trades"]["openPositions"]
        assert all(o["status"] == "filled" for o in report["orders"])
        stats = next(c for c in report["currencies"] if c["currency"] == "USDT")
        assert abs(cash - stats["endingBalance"]) < D("0.01")
        if key in ("test", "repeat", "reverse"):
            assert stable(report) == stable(reference)
        print(key, len(actual), stats["endingBalance"], stats["maxDrawdownPercent"])


if __name__ == "__main__":
    verify()
