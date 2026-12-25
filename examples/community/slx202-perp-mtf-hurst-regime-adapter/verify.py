"""Offline audit of the documented ETH replay. Python 3.10+, standard library only."""

import csv
import json
import math
import sys
from collections import Counter
from decimal import Decimal, ROUND_CEILING, ROUND_DOWN, getcontext
from pathlib import Path
from statistics import stdev

getcontext().prec = 40
D = Decimal
HOUR = 3_600_000_000_000


def load(folder, hours):
    with (folder / f"binance-usdm-ETHUSDT-{hours}h-2025.csv").open(newline="") as source:
        return [(int(row["timestamp"]) * 10**6, D(row["high"]), D(row["low"]), D(row["close"]))
                for row in csv.DictReader(source)]


def variance_ratio(returns):
    # Independent direct sums of four adjacent demeaned log returns.
    n = len(returns)
    mean = math.fsum(returns) / n
    centered = [r - mean for r in returns]
    one = math.fsum(x * x for x in centered) / (n - 1)
    four = math.fsum(sum(centered[i:i+4]) ** 2 for i in range(n - 3))
    return four / (4 * (n - 3) * (1 - 4 / n)) / one


def audit(folder, report):
    bars = load(folder, 1)
    ranges = load(folder, 4)
    assert len(bars) == 8760 and len(ranges) == 2190
    close = [b[3] for b in bars]
    breaks = {}
    for j, (t, high, low, price) in enumerate(ranges):
        group = bars[4*j:4*j+4]
        assert (t, high, low, price) == (group[-1][0], max(b[1] for b in group),
                                         min(b[2] for b in group), group[-1][3])
        if j >= 6:
            ceiling = max(b[1] for b in ranges[j-6:j])
            floor = min(b[2] for b in ranges[j-6:j])
            if price > ceiling or price < floor:
                breaks[t] = (1, ceiling) if price > ceiling else (-1, floor)

    returns = [math.log(float(b / a)) for a, b in zip(close, close[1:])]
    atr, z, means = [], [], []
    for i, (_, high, low, price) in enumerate(bars):
        tr = max(high, close[i-1]) - min(low, close[i-1]) if i else high - low
        prior = atr[-1] if atr else 0
        atr.append(prior + (tr - prior) / min(i+1, 24))
        base = close[i-24:i]
        means.append(sum(base) / 24 if i >= 24 else D(0))
        z.append((price - means[-1]) / stdev(base) if i >= 24 else D(0))

    # Run the rules without the Engine. Orders cannot use any bar after i-1.
    root = Path(__file__).parent
    settings = json.loads((root / "backtest.json").read_bytes())["strategies"][0]["payload"]
    results = json.loads(report.read_bytes(), parse_float=D)
    assert results["faultedStrategies"] == [] and results["trades"]["openPositions"] == 0
    fills = results["fills"]
    stops = {o["createdTime"]: o for o in results["orders"] if o["type"] == "stopMarket"}
    hours, counts, fees, pnl, exits = (Counter() for _ in range(5))
    mode = active = None
    k = 0
    for i in range(169, len(bars)):
        now, high, low, price = bars[i]
        prev = now - HOUR
        assert bars[i-1][0] == prev
        vr = variance_ratio(returns[i-169:i-1])
        mode = "trend" if vr > 1.10 else "fade" if vr < 0.90 else mode
        cutoff = now >= settings["flattenAt"]
        if mode and not cutoff:
            hours[mode] += 1

        if active:
            gap = side * (close[i-1] - level)
            reason = None
            if (low <= stop if side == 1 else high >= stop):
                reason = "stop"
            elif cutoff:
                reason = "cutoff"
            elif active != mode:
                reason = "flip"
            elif i - opened >= (48 if active == "trend" else 12):
                reason = "time"
            elif active == "trend" and prev % (4*HOUR) == 0 and gap <= 0:
                reason = "failed break"
            elif active == "fade" and gap >= 0:
                reason = "center"
            if reason:
                p = results["positions"][k]
                assert p["tsClosed"] == now and p["side"] == "flat"
                assert (reason == "stop") == (p["exitReason"] == "stop")
                pair = fills[2*k:2*k+2]
                assert pair[-1]["eventTime"] == now
                fees[active] += sum(D(f["commission"].split()[0]) for f in pair)
                pnl[active] += D(p["realizedPnl"].split()[0])
                exits[reason] += 1
                active = None
                k += 1
            continue

        if cutoff or not mode:
            continue
        if mode == "trend":
            side, level = breaks.get(prev, (0, None))
        else:
            side = (1 if z[i-2] <= -2 < z[i-1] <= -1 else
                    -1 if z[i-2] >= 2 > z[i-1] >= 1 else 0)
            level = means[i-1]
        if not side:
            continue
        distance = (atr[i-1] * (3 if mode == "trend" else 2)).quantize(D(".01"), ROUND_CEILING)
        risk = distance + D(".001") * close[i-1] + D(".02")
        qty = min(settings["riskBudgetUsdt"] / risk, settings["exposureCapUsdt"] / close[i-1])
        qty = qty.quantize(D(".001"), ROUND_DOWN)
        trade = fills[2*k]
        assert trade["eventTime"] == now and D(trade["lastQty"]) == qty
        assert trade["side"] == ("buy" if side == 1 else "sell")
        assert D(trade["lastPx"]) == price + side * D(".01")
        stop = D(trade["lastPx"]) - side * distance
        assert D(stops[now]["triggerPrice"]) == stop
        active, opened = mode, i
        counts[mode] += 1

    stats = results["currencies"][0]
    assert active is None and k == len(results["positions"]) == len(stops)
    assert len(fills) == 2 * k and sum(fees.values()) == stats["totalCommissions"]
    assert sum(pnl.values()) == stats["totalPnl"] == stats["endingBalance"] - stats["startingBalance"]
    for label in ("trend", "fade"):
        print(label, hours[label], f"{hours[label]/sum(hours.values()):.4%}", "trades", counts[label],
              "fees", fees[label], "net", pnl[label])
    print("Exits", dict(exits))


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Run with assertions enabled.")
    audit(Path(sys.argv[1]), Path(sys.argv[2]))
