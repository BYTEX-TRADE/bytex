"""Check the archived output against replays and reconstruct decisions using CSV slices."""
import csv
from datetime import datetime, date, timezone, timedelta
from decimal import Decimal as D
from pathlib import Path
import json

EX = Path(__file__).resolve().parent
DAY = timedelta(days=1)


def read(path):
    return json.loads(path.read_text(), parse_float=D)


def when(ns):
    return datetime.fromtimestamp(ns // 1_000_000_000, timezone.utc).date()


def signals(symbol, start, end):
    with (EX / "obj" / (symbol + "USDT.csv")).open() as file:
        prices = {date.fromisoformat(row[0]) + DAY: D(row[4]) for row in csv.reader(file)}
    active = set()
    held = False
    events = []
    t = start
    while t + DAY < end:
        for n, m in [(20, 10), (55, 20), (90, 30)]:
            history = [prices[t - DAY * j] for j in range(1, n + 1)]
            if prices[t] > max(history):
                active.add(n)
            if prices[t] < min(history[:m]):
                active.discard(n)
        if held != (len(active) >= 2):
            held = not held
            events.append((t + DAY, symbol, "buy" if held else "sell"))
        t += DAY
    if held:
        events.append((end, symbol, "sell"))
    return events


def stable(report):
    return {k: v for k, v in report.items() if k not in
            ("runId", "runStarted", "runFinished", "elapsedSeconds")}


def economics(report):
    return sorted((f["eventTime"], f["marketKey"], f["side"], f["lastQty"], f["lastPx"],
                   f["commission"]) for f in report["fills"])


reference = read(EX / "result.json")
for key in ("test", "repeat", "reverse", "stress", "dev"):
    result = read(EX / "obj" / key / ("channels-" + key) / "result.json")
    dev = key == "dev"
    start = date(2021, 3, 1) if dev else date(2024, 1, 1)
    end = date(2023, 12, 31) if dev else date(2026, 11, 30)
    expected = sorted(signals("BTC", start, end) + signals("PAXG", start, end))
    actual = sorted((when(f["eventTime"]), f["strategyId"].split("-")[1], f["side"])
                    for f in result["fills"])
    assert expected == actual and all(o["status"] == "filled" for o in result["orders"])
    assert not result["faultedStrategies"] and not result["trades"]["openPositions"]
    balance = D(10000)
    for fill in result["fills"]:
        sign = 1 if fill["side"] == "sell" else -1
        balance += sign * D(fill["lastQty"]) * D(fill["lastPx"]) - D(fill["commission"].split()[0])
    stats = next(x for x in result["currencies"] if x["currency"] == "USDT")
    assert abs(balance - stats["endingBalance"]) < D("0.01")
    if key in ("test", "repeat"):
        assert stable(result) == stable(reference)
    if key == "reverse":
        assert economics(result) == economics(reference)
    print(key, len(actual), stats["endingBalance"], stats["maxDrawdownPercent"])
